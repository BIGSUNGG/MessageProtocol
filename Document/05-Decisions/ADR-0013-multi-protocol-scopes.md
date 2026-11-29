---
project: DS_MessageProtocol
type: adr
status: accepted
tags: [adr, registry, multi-protocol, api, diagnostics]
updated: 2026-11-30
---

# ADR 0013: 다중 프로토콜 스코프 — 한 프로세스에서 독립된 MessageId 공간

## Status

Accepted (2026-11-30) — 구현 MP-F10, 버전 3.5.0 (minor)

## Context

여러 모듈(프로토콜)이 **같은 프로세스**에서 각자의 MessageId 대역을 쓰려는 요구가 있다. 지금은 등록·디스패치 테이블 7개가 전부 `MessageSerializer` 의 프로세스 전역 static 이다:

| 테이블 | 키 → 값 |
| ------ | ------- |
| `_registeredTypes` | `Type` → 0 (등록 표시) |
| `_registeredMessageIds` | wire `MessageId` → `Type` |
| `_genericClassIds` | `Type` → `ClassId` |
| `_writerDispatch` | `Type` → object writer |
| `_readerDispatch` | wire `MessageId` → object reader |
| `_genericReaderDispatch` | `(MessageId, ClassId)` → object reader |
| `_registeredGenericIds` | `(MessageId, ClassId)` → `Type` |

그래서 서로 다른 두 프로토콜이 같은 id 를 쓰면 **마지막 등록이 이기고**, 수신 측은 다른 프로토콜의 타입을 조용히 자기 것으로 해석한다. 배포 단위가 나뉜 모듈에서는 이것이 "그냥 다른 대역을 쓰자" 는 구두 약속으로만 막혀 있었다.

두 가지 제약이 설계를 좁힌다.

1. **와이어에 프로토콜 태그가 없다.** 헤더는 flags·category·24비트 id(제네릭이면 +ClassId 3바이트)뿐이다. 태그를 추가하면 모든 프레임·레이아웃 지문·골든 스냅샷·이미 배포된 프레임과 호환되지 않고, ADR-0006(스키마 진화 동결)의 전제도 깨진다.
2. **핫패스는 static 테이블을 읽지 않는다.** `Serialize<T>`/`Deserialize<T>` 는 등록 시 채워지는 `SerializerCache<T>` 만 본다(성능 계약 F7). 스코프를 도입해도 프레임당 비용은 0 이어야 한다.

## Decision

### 1. 스코프 하나 = 테이블 7개를 소유한 객체 하나

`ProtocolScope`(`MessageProtocol.Serialize`)가 위 7개 테이블을 **인스턴스 멤버**로 소유한다. `MessageSerializer` 의 공개 static 메서드는 `ProtocolScope.Default` 로 위임하는 얇은 껍데기만 남긴다 — 구현은 한 벌이고, 기본 스코프 경로의 코드 변화는 "static 테이블 참조 → `Default` 인스턴스 참조" 뿐이다. 제네릭 핫패스(`SerializerCache<T>`)는 손대지 않는다.

### 2. 기본 스코프는 종전과 100% 동일

- `MessageSerializer.*` 의 시그니처·동작·바이트·레이아웃 지문·카탈로그 행·골든 스냅샷 **전부 불변**.
- 기본 스코프의 이름은 `"default"` 이고, `ProtocolScope.For("default")` 는 **같은 인스턴스**를 돌려준다(이름으로 기본을 조회하는 호출자가 빈 두 번째 스코프를 받아 조용히 빈 카탈로그를 보는 사고 방지).
- 식별자는 `MessageProtocolId`(값 동등성, `Default` 싱글턴)다. `struct` 가 아니라 `class` 인 이유: `default(MessageProtocolId)` 가 "아무 것과도 같지 않은 스코프" 가 되어 조회 키로 쓰이면 조용히 빈 결과를 돌려주는 함정이 생기므로, 존재하지 않는 id 를 `null` 로만 표현한다.

### 3. 한 CLR 타입은 정확히 한 스코프

프로세스 전역 `Type → ProtocolScope` 소유 맵을 두고, 등록 시점에 타입 소유권을 **먼저** 주장한다(claim-first, KI-38 의 두 번째 차원). 두 번째 스코프가 같은 타입을 등록하려 하면 **`ProtocolScopeMismatchException` + `MSGPROT101`** 이고, 등록은 발행되지 않으며 소유권·타입 표는 그대로다(되돌림 프로브: 실패한 등록 뒤 같은 타입을 다른 id 로 등록하면 성공해야 한다).

왜 필요한가: 소유권 검사가 없으면 object 디스패치가 alpha 메시지를 beta 테이블에 넣어도 아무도 막지 않는다 — 같은 CLR 타입이 두 id 로 등록되어 송신 측은 alpha 로 쓰고 수신 측은 beta 로 읽는, **정확히 이 기능이 없애려는 오해**가 재현된다.

### 4. 교차 스코프 프레임은 명시적으로 거부한다

와이어에 태그가 없으므로 수신 측은 "이 프레임이 어느 프로토콜 것인지" 알 수 없다. 그래서 프레임을 **다른 스코프로** 읽으려 한 사실 자체를 실패로 만든다: 디스패치 키가 없을 때, 같은 id 를 가진 **유일한 다른 스코프**가 있으면 `ProtocolScopeMismatchException` + **`MSGPROT102`**(그 스코프 이름을 메시지에 적는다), 없으면 종전 그대로 `KeyNotFoundException`.

`ProtocolScopeMismatchException` 은 **`KeyNotFoundException` 을 상속**한다. 미등록 id 의 공개 예외 계약(수신 루프가 `KeyNotFoundException` 을 잡는다)을 깨지 않으면서, 진단 코드를 원하는 호출자만 `DiagnosticCode` 를 읽는다.

### 5. 생성기는 어셈블리 단위 속성 하나로 스코프를 지목한다

```csharp
[assembly: MessageProtocolScope("billing")]
```

- **있으면**: 그 어셈블리의 생성 등록 호출이 `ProtocolScope.For("billing").RegisterHasIdMessage<…>(…)` 처럼 **호출 지점에서** 스코프를 지목한다. 별도 "스코프 생성" 이니셜라이저를 두지 않는 이유: 한 어셈블리 안의 모듈 이니셜라이저 실행 순서는 보장되지 않으므로, 스코프를 만드는 초기화가 등록보다 늦게 돌면 등록이 조용히 기본 스코프로 들어간다.
- **없으면**: 종전과 **바이트 단위로 동일한** `MessageSerializer.RegisterHasIdMessage<…>(…)` 를 방출한다. 지문·와이어 레이아웃은 스코프와 무관하게 같다(와이어에 태그가 없으므로).
- **빈/공백 id**: 모듈 이니셜라이저에서 `ProtocolScope.For` 가 던지면 소비자 어셈블리가 `TypeInitializationException` 으로 로드 시점에 죽는다 — 선언 위치와 무관한 지점에서. 그래서 컴파일 타임 **`MSGPROT024`(Error)** 로 막고, 생성 코드는 기본 스코프로 폴백해 진단만 남긴다.
- `RegisterPopulate<T>` 는 스코프와 무관한 타입 내재 등록이라 종전대로 `MessageSerializer` 를 쓴다.
- **제네릭 구성 ClassId 조회도 호출 지점의 스코프를 쓴다.** 생성된 `Serialize` 의 쓰기 ClassId 와 `Deserialize` 의 KI-5 기대 ClassId 가 모두 `{registrationTarget}.GetGenericClassId<…>()` 다(기본 스코프면 종전 그대로 `MessageSerializer.GetGenericClassId<…>()`). 생성 코드가 스코프 등록 없이 기본 스코프를 읽으면 스코프 어셈블리에서 (a) 등록된 구성인데도 ClassId 가 0 이라 쓰기가 즉시 실패하고, (b) 읽기 기대값 0 이 대조 게이트를 휴면시켜 같은 선언의 다른 구성 프레임을 조용히 재해석한다. 같은 이유로 미등록 구성 안내 문구와 미등록 타입 안내 문구도 **그 스코프를 지목**한다(`ProtocolScope.For("x").RegisterGenericConstruction` / `.RegisterType`) — 기본 스코프를 지목하면 안내를 따른 소비자가 같은 예외를 다시 만난다.

### 6. 카탈로그는 스코프별로 답하되 골든 스키마는 불변

| API | 의미 |
| ---- | ---- |
| `MessageCatalog.Snapshot(ProtocolScope)` | 그 스코프의 선언 계약 |
| `MessageCatalog.Verify(expected, scope)` | 그 스코프의 테이블로 검증 |
| `MessageCatalog.ProtocolIds()` | 선언 계약을 1개 이상 가진 스코프 id 목록(정렬) |
| `Snapshot()` / `Verify(expected)` | 종전 그대로 **기본 스코프** |

`MessageContract` 는 6필드 그대로다 — 스코프는 행 키가 아니라 **조회 인자**다. 그래서 골든 파일 스키마·직렬화 바이트·기존 `Verify` 호출자가 모두 무변경이다.

## Alternatives considered

- **와이어에 프로토콜 태그 추가.** 수신 측이 스스로 판단할 수 있게 되지만 모든 프레임·지문·골든이 바뀌는 파괴적 변경이고 ADR-0006 의 동결 전제와 충돌한다. 기각.
- **컴파일 타임에 스코프별 id 대역 오프셋.** 사용자가 쓴 id 가 조용히 변형되어(디버깅·문서·상호운용 모두) 와이어 바이트가 스코프마다 달라진다. 기각.
- **`[Message(Protocol = "…")]` 처럼 타입 단위 속성.** 한 어셈블리에서 두 프로토콜을 섞는 용도에는 맞지만, 모듈 경계(=어셈블리)가 흐려지고 생성기·카탈로그 표면이 커진다. 지금 요구는 "모듈마다 독립 대역" 이다. 기각(필요해지면 별도 ADR).
- **`ProtocolScope` 를 `struct` 로.** `default` 값이 이름 없는 스코프로 동등 비교되어 소유권·조회 키 함정이 생긴다. 기각.
- **`AsyncLocal` 앰비언트 스코프.** 프레임마다 "지금 어느 스코프인가" 를 암묵적으로 결정하고 핫패스에 상태 조회를 넣는다. 명시적 인자보다 읽기 어렵고 성능 계약에도 불리. 기각.
- **스코프별 어셈블리 로드 컨텍스트(ALC).** 타입 격리는 얻지만 로드 가능 컨텍스트·언로드·Unity 지원 비용이 크고, 같은 id 두 타입은 ALC 로도 해결되지 않는다(같은 ALC 안의 문제). 기각.

## Consequences

- 같은 wire `MessageId` 를 쓰는 두 타입이 한 프로세스에 **공존**하고, 스코프가 해석을 결정한다. 대신 **한 CLR 타입은 한 스코프에 고정**된다(같은 타입을 두 스코프에 다른 id 로 등록하는 것은 금지 — 그것이 오해의 원인이다).
- 스코프 간 id 대역 협의가 필요 없다. 대신 **"어느 스코프로 읽을지" 는 수신 측 책임**이다(전송 계층·앱 라우팅). 이 ADR 은 와이어를 바꾸지 않으므로 그 결정을 프레임에 심을 수 없다.
- `RegisterAssembly` 동작 불변: 각 어셈블리의 모듈 이니셜라이저가 자기 스코프를 스스로 지목하므로 호출 순서·부분 로드에 영향받지 않는다.
- 핫패스 비용 0: 제네릭 경로는 여전히 `SerializerCache<T>` 만 읽는다. 스코프는 object 디스패치·등록·카탈로그에서만 등장한다.
- 실패 계약: 같은 스코프 내 중복 등록은 종전대로 `InvalidOperationException`, 교차 스코프는 `ProtocolScopeMismatchException`(`KeyNotFoundException` 파생) — 기존 catch 블록이 그대로 동작한다. 미등록 id 메시지 문구도 불변(스코프 정보만 앞에 붙는다).
- **알려진 한계(미해결, 후속)** — `object`(또는 타입 매개변수 `T`) 멤버를 가진 메시지의 생성 코드는 멤버 디스패치를 여전히 `MessageSerializer.SerializeToWriter` / `DeserializeFromReader`(기본 스코프)로 방출한다(`Source/MessageProtocol.CodeGenerator/Generate/MessageSerializeCodeEmitter.Member.cs:442`, `:462`). 그런 멤버를 가진 스코프 어셈블리 메시지는 스코프 대신 기본 스코프에서 해석된다. 이 ADR 의 범위(등록·디스패치 테이블·ClassId 조회) 밖이라 고치지 않았고, 테스트도 그 조합을 약속하지 않는다.
- 진단·예외 코드: `MSGPROT024`(빌드, 잘못된 `[assembly: MessageProtocolScope]`), `MSGPROT101`(`TypeOwnershipCode`, 타입 소유 충돌), `MSGPROT102`(`FrameOwnershipCode`, 교차 스코프 프레임).
- 카탈로그 골든·`Verify` 스키마·직렬화 형식 불변. 스코프별 검증은 새 오버로드로만 들어간다.

## 버전 정책

**3.5.0 (minor).** 추가형이다 — 기본 스코프의 프레임 바이트·레이아웃 지문·카탈로그 골든·공개 API 가 모두 그대로이고, 스코프는 옵트인(어셈블리 속성 한 줄)이다. 기존 소비자는 아무 것도 바꾸지 않아도 되고 기존 프레임은 계속 같은 타입으로 해석된다. 파괴적 판정 요소가 없으므로 4.0.0 이 아니며, **마이그레이션 문서도 필요 없다**(멀티 프로토콜을 쓰려는 경우에만 속성 추가). 이 판정 근거는 [MP-F10 보고서](../../.crew/audit/lfeat/MP_wave2_report.md) 에도 기록했다.

## 검증

- `Test/MessageProtocol.Tests/ProtocolScopeTests.cs` 17건: 기본 스코프 동일성, 같은 id → 스코프별 다른 타입, 교차 스코프 프레임 거부(`MSGPROT102`), 타입 소유 충돌(`MSGPROT101`), **다른 스코프에서 관측하는** 클레임 해제, 스코프별 카탈로그 + 기본 골든 불변, 생성기 스코프 방출/기본 방출 대조(제네릭 ClassId 조회 포함), 스코프가 지문을 바꾸지 않음, `MSGPROT024`, 스코프 제네릭 구성 왕복, 같은 선언의 다른 구성 ClassId 거부(KI-5), 두 스코프가 함께 소유한 id 의 미등록 처리, 스코프 위임 표면(`SerializePooled`·`SerializeToWriter`·`DeserializeExact`·`DeserializeFromReader`), 리플렉션 등록 오버로드의 스코프 발행, 스코프를 지목하는 미등록 안내 문구.
- 기존 482건 회귀 0 (net8.0·net9.0 각각 499 통과 — 신규 17건 포함), 빌드 경고 0·오류 0(`--no-incremental` 포함), 골든 카탈로그 무변경.
- 되돌림 프로브 (각각 해당 테스트만 실패하는 것을 확인): (1) 생성 코드의 제네릭 ClassId 조회를 기본 스코프로 되돌리면 제네릭 3건 실패, (2) 등록 실패 경로에서 클레임 해제를 빼면 다른 스코프 재등록 테스트 실패, (3) "유일한 다른 소유자" 가드를 첫 소유자 반환으로 넓히면 다중 소유 테스트 실패, (4) 미등록 안내를 기본 스코프로 되돌리면 안내 테스트 실패.
- 클레임 누수는 **같은 스코프 재시도로는 관측되지 않는다**: `ClaimTypeOwnership` 이 "이 스코프가 이미 소유" 를 성공으로 처리하므로, 누수를 보려면 **다른 스코프**에서 같은 타입을 등록해야 한다. 리뷰 지적(N3)이 바로 이 점이었다.
