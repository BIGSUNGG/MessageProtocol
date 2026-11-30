---
project: DS_MessageProtocol
type: architecture
status: approved
tags: [feature-spec, rewrite, parity]
updated: 2026-11-29
---

# Feature Spec — 재작성 프로젝트 지원 기능

`Legacy/` 참조 구현이 지원하는 기능을 새 구현에서도 그대로 지원한다.
이 문서는 지원 범위(스펙)만 정의하며, 구현 방식은 재작성하며 바뀔 수 있다.

- **참조 구현**: `Legacy/` (Source · Test 50 · Examples · Document)
- **Legacy 문서**: `Legacy/Document/` (00-AI ~ 06-Troubleshooting)
- **판정 기준**: 아래 기능 스펙 + Legacy `Test/` 50개 테스트와 동등한 동작

## F1. 와이어 헤더

| 항목 | 스펙 |
| --------- | ----------------------------------------------------------------- |
| Byte 0 | flags(상위 니블) + category(하위 니블) |
| ID 메시지 | 헤더 4바이트. `MessageId = (headerByte << 24) \| (value & 0x00FFFFFF)` |
| NonId 메시지 | 헤더 1바이트 |
| 제네릭 메시지 | 헤더 7바이트: 플래그 Generic(0) + MessageId 24비트 + 구성 클래스 ID 24비트 ([ADR-0004](../05-Decisions/ADR-0004-Generic-Message-Wire-Format.md)) |
| ID 값 범위 | `0 .. 2^24-1` |

헤더 규칙은 직렬화 런타임과 코드 생성기가 공유하는 단일 소스(Legacy: `Source/Shared` Link Compile)에서 온다. 생성 `Deserialize(ref reader)` 는 헤더를 건너뛰지 않고 타입의 MessageId 와 비교해 불일치 프레임(다른 타입의 바이트·위조 NonId 헤더·변조 id)을 진입에서 `InvalidDataException` 으로 거부한다(Known-Issues KI-5) — 합법 프레임의 와이어 바이트는 불변. 수동 구현도 같은 비교를 권장한다.

`NonId` 타입은 와이어에 타입 정체성이 없다(모든 NonId 프레임 헤더 `0x10`, id `0x10000000` — 하위 24비트 값 0 으로 NonId 플래그 비트만 설정된 값). 그래서 **프레임 길이가 유일한 계약**이다 — 프레임 경계를 아는 진입로(생성 `Deserialize(byte[])`, `MessageSerializer.Deserialize<T>(byte[]|Span|Memory)`, `DeserializeExact<T>`)는 이 타입이 프레임을 끝까지 소비하지 못하면 `InvalidDataException` 으로 거부한다(감사 MP-SEC-001). 같은 길이의 NonId 두 타입은 원리적으로 구분 불가이며(KI-5), 와이어에 바이트를 추가하지 않는 한 검출할 수 없다. `Deserialize<T>(ref MessageBufferReader)` 는 호출자가 경계를 소유하므로 잔여 바이트를 검사하지 않는다.

## F2. 메시지 종류·카테고리

| 속성 | 역할 |
| -------------------------------- | ---------------------------- |
| `Message(MessageKind kind = Automatic, uint id = 0, MessageCategory category = Category0)` | 메시지 선언의 유일한 속성. `kind=Automatic`(기본)은 계층에서 자동 추론 — 조상에 메시지가 있으면 Child, 없고 동일 컴파일에 `[Message]` 파생이 있으면 Parent, 나머지 Standalone. `id` 생략(0)이면 타입 FullName 의 FNV-1a 해시 24비트 (`MessageIdHash` 단일 소스, 알고리즘 동결), 명시하면 수동 할당(Automatic+수동 조합 가능, 수동 0 은 표현 불가). 해시 충돌은 `MSGPROT016`, Child 위치 해시 0 은 `MSGPROT017` 로 거부(자동 재해시 없음 — 와이어 안정성). 제네릭 선언부에 쓰면 선언 MessageId 만 id 값으로 대체(구성 선언은 기존 `[GenericMessage]`). `[Message]` 조상은 자식의 루트 요건을 만족(참조 어셈블리 베이스 상속 지원) |
| `MessageKind.Standalone` | 독립 ID 메시지 |
| `MessageKind.Parent` | 부모 메시지 — 상속 계층의 꼭대기 (구 GroupRoot) |
| `MessageKind.Child` | 자식 메시지 — 부모 필수, 수동 id ≠ 0 (구 GroupElement). 해시가 0 이면 `MSGPROT017` |
| `MessageKind.NonId` | ID 없는 메시지. id·category 인자 금지 — 위반·정의 밖 kind 값은 `MSGPROT018` |
| `category` 인자 | 카테고리 니블 — 값 범위 **0 .. 15**(벗어나면 `MSGPROT013`, 조용한 `& 0x0F` 마스킹 없음). 기본값 `Category0`. `[Flags]` 열거형이라 `Category1`·`Category4` 를 결합한 값(5)은 **다른 단일 카테고리로 조용히 해석**되고 `CategoryMask`(0x0F)는 `Category15` 와 구분되지 않으므로, 항상 단일 카테고리 멤버만 쓴다 |
| `GenericMessage(typeof(닫힌 구성), ClassId)` | 제네릭 구성 선언 — 선언부·캐리어 등 임의 타입 선언에 구성마다 반복 부착 (`AllowMultiple`). `ClassId` 범위 **1 .. 2^24-1**(MessageId 와 같은 3바이트 와이어 슬롯 — 벗어나면 컴파일 진단). 제네릭 선언에는 `[Message]` 필수, 구성 미선언 직렬화는 예외 ([ADR-0005](../05-Decisions/ADR-0005-Generic-Attribute-Unification.md)) |

- 메시지 타입은 `partial` 선언이 필수.
- 그룹 계층 규칙 위반은 컴파일 진단으로 거부 (F5).
- **와이어 MessageId 는 프로토콜 내에서 유일**해야 한다 — 조립된 ID(헤더 flags + category + 24비트 값)가 같은 두 메시지 타입은 `MSGPROT014` 로 컴파일 거부된다(방치하면 모듈 로드 시 등록 충돌로 어셈블리 로드가 실패한다). 판정 대상은 실제로 등록될 형태뿐이다. 제네릭 선언은 런타임 키가 (MessageId, ClassId) 이다 — 같은 선언의 중복 선언은 구성 충돌 검사(`MSGPROT008`)가, 서로 다른 두 선언이 같은 (MessageId, ClassId) 조립 키를 쓰는 경우는 `MSGPROT015` 가 담당한다.

## F3. 멤버 타입 지원

| 분류 | 지원 |
| ------ | ------ |
| 프리미티브 | `bool, byte, sbyte, short, ushort, int, uint, long, ulong, float, double, decimal, char` |
| 문자열 | `string` (nullable 허용) |
| 열거형 | underlying 프리미티브로 직렬화 |
| 컬렉션 | 1차원 배열 `T[]`, `List<T>`, `IList<T>`, `Dictionary<TKey,TValue>`, `HashSet<T>` (요소 타입은 재귀적으로 위 규칙 적용 — [ADR-0012](../05-Decisions/ADR-0012-collection-member-types.md)) |
| 널러블 값 타입 | `T?` (`T` 는 프리미티브·enum·중첩 구조체 등 지원 타입 — 1바이트 태그 + 값) |
| 중첩 메시지 | 직렬화 대상 객체 멤버 (그래프 수집) |
| 다형 멤버 | 추상 메시지 타입 멤버 — 런타임 디스패치로 구체 요소를 헤더째 기록 |
| 순환 참조 | 객체 아이디 백레퍼런스로 처리 (무한 루프 없이 round-trip). null 참조는 `ReferenceKind.Null` 로 쓰고 추적 컨텍스트에 등록하지 않는다(등록 시 id 중복 발급 — Known-Issues KI-30) |
| byte 데이터 | `byte[]` (길이 + 내용) |

미지원 타입은 컴파일 타임 에러 진단으로 거부한다 (조용한 스킵 없음).

직렬화 멤버 선택은 `MessageIgnore` > `MessageInclude` > public 접근성 순이며, 정적 멤버와 **인덱서**는 제외한다 — 인덱서는 인수를 받아야 하므로 와이어 멤버가 될 수 없고, Roslyn 심볼 이름이 `this[]` 라 포함 시 `message.this[]` 같은 문법 오류 코드가 생성된다(Known-Issues KI-23).

와이어 페이로드 **멤버 순서**는 베이스 체인을 루트 쪽부터 내려온 선언 순서이며, 파생이 같은 이름으로 그림자 제거한 멤버는 **베이스의 위치를 유지한 채 파생 심볼(타입)로 기록**된다 — `TypeMetadata.GetWireMembers` 단일 구현을 이미터·그래프가 공유한다. 순서는 송수신 와이어 호환의 일부이므로 `Dictionary` 열거 같은 BCL 구현 세부에 의존하지 않는다(Known-Issues KI-4).

컬렉션 길이·개수 접두사는 할당 전에 **개수 상한과 남은 버퍼 양쪽**으로 검증한다 — 상한(`MessageBufferReader.DefaultMaxCollectionLength = 1_000_000`, 리더 단위 조정)은 컬렉션 멤버(`Dictionary`·`HashSet`·`T[]`·`List<T>`)가 `ReadCollectionLength()` 로 접두사를 읽어 초과 시 `InvalidDataException`(audit MP-SEC-002, 3.6.3 — 종전에는 dictionary/set 만 적용됐고 배열·List 는 생 `ReadInt32()` 였다). **원소가 1바이트 고정인 컬렉션(`byte[]`·`sbyte[]`·`List<byte>`·`List<sbyte>`)은 상한 밖**이며 `ReadFrameBoundedCollectionLength()` 로 읽는다 — 할당이 이미 프레임 길이에 비례하므로 상한이 막을 증폭이 없고, 상한을 적용하면 정상적인 1MB+ 바이너리 페이로드가 거부된다(3.6.3 회귀, 3.6.4 수정 — DS_RPC 는 모든 호출 파라미터를 `byte[]` 로 직렬화한다). 이 멤버는 접두사를 읽은 뒤 `개수 > Remaining` 이면 **스스로** `EndOfStreamException` 으로 거부하므로, 생성 판독뿐 아니라 손으로 쓴 판독도 남은 바이트를 넘는 개수로 할당하지 않는다(3.6.5, MP-SEC-003). `Memory<byte>`/`ReadOnlyMemory<byte>` 멤버는 지원하지 않는다(생성 시 `MSGPROT006`). 남은 버퍼 대조는 — 고정 크기 요소는 `길이×요소크기 ≤ Remaining` 정확 검증, 그 밖의 요소는 `개수×요소최소와이어 ≤ Remaining` 상한 검증, 초과 시 `EndOfStreamException` (손상·악성 패킷의 거대 할당 차단). **고정 크기 다바이트 원소(`int[]`·`double[]`·`char[]`·`List<long>` …)는 `DefaultMaxCollectionLength` 가 증폭을 막지 못한다** — 생성 판독의 `길이×요소크기 ≤ Remaining` 정확 검증이 이미 증폭을 차단하므로 상한은 합법 프레임만 거부할 수 있다(writer/reader 비대칭, MP-ARCH-020 — 기록만, 수정 보류). 요소 최소 와이어는 `GetMinimumElementWireSize` 가 타입별로 계산한다 — 고정 프리미티브는 그 크기(`decimal` 16, `bool` 1), `string`·배열·`List`/`IList` 는 길이 접두사 4, 그래프 안 참조형은 참조 태그 1, 값 타입은 와이어 멤버 최소 크기의 합(순환 가지는 0 기여). 반드시 **하한**이어야 하며 과대 추정은 합법 프레임 거부이므로 확신 없는 타입은 1로 둔다(Known-Issues KI-48). 합이 0 인 원소 타입(와이어 멤버가 없는 구조체)은 하한이 0 이라 이 가드가 성립하지 않으므로 **생성 시 `MSGPROT021`(Error)로 거부**한다 — 0 을 1 로 올리던 종전 클램프는 그 타입의 정상 프레임을 전부 거부했다(audit MP-ARCH-001, Known-Issues KI-48 정정).

bool 와이어 1바이트는 0·1 만 허용한다 — 그 밖의 값은 `InvalidDataException` 거부(Known-Issues KI-46).

decimal 와이어 16바이트는 재해석 전에 flags 를 검증한다 — 스케일 >28 또는 예약 비트 존재 시 `InvalidDataException` 거부 (무효 스케일의 런타임 내부 크래시 경로 차단).

문자열은 엄격 UTF-8 로 인코딩·디코딩한다 — 고립 서로게이트가 있는 문자열은 쓰기에서 인코딩 예외로 거부하고, 무효 UTF-8 바이트는 읽기에서 `InvalidDataException` 으로 거부한다 (대체 문자로의 조용한 변환 없음 — 왕복 문자열 변형·와이어 손상 은폐 차단).

문자열 쓰기는 **ASCII 우선 예약**을 쓴다 — 전부 ASCII(7비트)면 UTF-8 크기가 문자 수와 정확히 같으므로 `4 + charCount` 를 예약하고, 비ASCII·서로게이트가 하나라도 있으면 종전 최악 상한(`4 + 3×charCount + 3`)을 예약한다. 와이어 바이트는 두 경우 모두 동일하고(같은 접두사 + 같은 UTF-8 페이로드), 대여 버퍼·sink 청크 요청만 작아진다 (audit MP-PERF-002, 3.6.3 — ASCII 1만 자 기준 대여 용량 32 KiB→16 KiB, sink `GetSpan` 요청 30,007→10,004 바이트).

문자열 길이 접두사는 int32 이며 `-1` 만 null, `0` 은 빈 문자열이다 — 그 외 음수(`-2`…`int.MinValue`)는 규약 위반이므로 읽기에서 `InvalidDataException` 으로 거부한다 (손상 프레임이 null 문자열로 조용히 복호되는 것 차단).

중첩 객체 깊이는 **쓰기·읽기 양쪽**에서 버퍼 단위 상한으로 제한한다 — 기본 상한은 `MessageBufferReader.DefaultMaxNestingDepth = MessageBufferWriter.DefaultMaxNestingDepth = 64`(writer 쪽 상수는 reader 쪽을 참조해 **구조적으로 동일**하게 고정 — 써서 보낼 수 있는 그래프는 상대가 기본 설정으로 읽을 수 있어야 한다). 생성 코드(그래프 내부 중첩 객체·그래프 밖 메시지 위임)와 런타임 경유 지점(`SerializeToWriter`·`DeserializeFromReader` — 타입 매개변수·추상 메시지 멤버와 수동 구현의 재귀)이 재귀 지점에서 `EnterNestedObject`·`LeaveNestedObject` 쌍을 호출하고, 상한 초과 시 읽기는 `InvalidDataException`(와이어 내용 불법 — 경계 `EndOfStreamException` 과 구분), 쓰기는 `InvalidOperationException`(호출자 그래프가 너무 깊음)으로 거부한다. 이 가드가 막는 것은 두 방향 모두에서 **catch 불가한 스택 오버플로(프로세스 즉시 사망)** 다 — 수신: 자기참조 메시지에 `ReferenceKind.NewObject` 1바이트씩만 늘어놓은 20KB 남짓한 적대 프레임(KI-14), 송신: 수만 노드 연결 리스트·깊은 트리, 또는 백레퍼런스가 추적되지 않는 런타임 디스패치 멤버로 돌아가는 **순환 그래프**(KI-25). 합법적으로 깊은 객체 그래프는 `new MessageBufferReader(buffer, maxNestingDepth)` · `MessageBufferWriter.Create(initialCapacity, maxNestingDepth)` 로 **양쪽 상한을 함께** 올려 처리한다.

메시지 타입 멤버는 세 경로로 나뉜다 — (1) 그래프 내부 타입(같은 컴파일의 구체 타입)은 백레퍼런스 추적 페이로드로, (2) 그래프 밖 **구체** 메시지(다른 어셈블리 등)는 그 타입의 생성 정적 `Serialize`/`Deserialize` 위임으로, (3) **추상 메시지 타입**(예: `abstract [Message(MessageKind.Parent)]` — 상속 전용이라 생성 정적 멤버가 존재하지 않는다)은 런타임 메시지 디스패치(`SerializeToWriter`·`DeserializeFromReader`)로 기록한다. (3) 은 와이어에 구체 요소의 헤더(MessageId)를 포함하므로 수신 측이 **등록된 구체 요소 타입과 파생 멤버를 그대로 복원**한다(다형 멤버 — 베이스 타입 페이로드로 써서 파생 필드를 잃는 일이 없다). (2)·(3) 경로(타입 매개변수 `T` 멤버 포함)도 **호출측 참조 추적 컨텍스트**를 공유한다 — 같은 인스턴스가 두 번 등장하면 두 번째부터 백레퍼런스로 기록되어 참조 동일성이 복원되고, 순환도 해당 프레임 안에서 백레퍼런스로 유한하게 종결된다(Known-Issues KI-9 해소). 잔존 제약 두 가지: 디스패치된 프레임 **내부**는 자체 컨텍스트를 써서 프레임 경계를 넘는 공유는 경계마다 1회 중복 기록되고(KI-25 깊이 가드가 무한 재귀는 차단), 디스패치 멤버 위치의 백레퍼런스는 2.2.0 부터 발생하므로 구버전 수신측(2.1.x)과 공유 참조 그래프를 주고받으려면 양측 모두 재생성이 필요하다. 세 판독 경로 모두 참조 태그 바이트를 검증해 규격 밖 값(3–255)은 즉시 `InvalidDataException` 으로 거부한다 — 손상·변조 프레임이 NewObject 로 조용히 해석돼 프레임 역동기화되는 일을 막는다(Known-Issues KI-36). 합법 태그(0/1/2)의 와이어 바이트는 불변이므로 기존 데이터는 그대로 복호된다.

**구체** 베이스(파생 메시지 타입이 존재하는 non-abstract 메시지 타입)를 멤버 정적 타입으로 쓰면 (1) 경로라 선언 타입 기준으로 기록되어 파생 인스턴스의 추가 멤버가 **조용히 유실**되고 복원 타입도 베이스가 된다 — 생성기가 `MSGPROT012` **경고**로 알린다(생성은 막지 않음: 베이스 필드만 보내는 것은 유효한 설계일 수 있고 `#pragma warning disable MSGPROT012` 로 억제 가능). 다형이 필요하면 베이스를 `abstract` 로 선언해 (3) 경로(런타임 디스패치)를 쓴다 (Known-Issues KI-29).

## F4. 멤버 제어

| 속성 | 역할 |
|------|------|
| `MessageIgnore` | 직렬화 제외 |
| `MessageInclude` | 직렬화 포함 힌트 |
| `VarInt` | `int`/`uint`/`long`/`ulong` 멤버를 옵트인 가변 길이로 기록 (미부여 = 종전 고정폭 — [ADR-0011](../05-Decisions/ADR-0011-varint-integer-encoding.md)) |

## F5. 코드 생성기 (컴파일 타임)

- 속성 붙은 `partial` 메시지 타입에서 `Serialize` / `Deserialize` / (ID면) `MessageId` 생성.
- `[ModuleInitializer]` 등록 코드 생성 → 모듈 로드 시 런타임에 자동 등록 (수동 등록 불필요).
- Incremental generator. 생성 텍스트는 **결정적**이다 — 로컬 이름 번호가 이미트 단위 상태(`EmitState`)라 같은 입력은 항상 같은 출력을 내고, 컴파일러 프로세스의 이전 컴파일 이력에 의존하지 않는다(Roslyn 의 생성 출력 비교가 무관한 편집에 무효화되지 않음 — Known-Issues KI-3). 측정(KI-10 측정 기록): 출력 스텝 자체는 `Compilation` 의존 때문에 매 편집 재실행되지만, 생성 텍스트가 동일하므로 Roslyn 의 출력 비교가 **생성 트리 교체·재컴파일을 막는다** — 남은 비용은 편집당 생성기 CPU 뿐이다.
- 제네릭 메시지 타입 지원: `[GenericMessage(typeof(닫힌 구성), ClassId = n)]` 단일 속성으로 구성 선언(선언부·캐리어 무관) — 헤더 플래그 Generic(0) + MessageId 뒤에 구성 클래스 ID 24비트 와이어, 선언 구성은 모듈 로드 시 자동 등록(송수신 무설정), 다중 타입 매개변수 지원. 제네릭 + 스탠드얼론 선언은 항상 제네릭 와이어이며 **구성 선언 필수**(미선언 직렬화는 예외) ([ADR-0005](../05-Decisions/ADR-0005-Generic-Attribute-Unification.md)).
- `[Message]` 단일 선언 속성: `MessageKind`·`uint id`·`MessageCategory` 생성자 인자로 종류·ID·카테고리를 모두 지정 — kind 기본 `Automatic` 은 종류·ID 없이 선언만으로 메시지 등록(종류는 상속 계층에서 추론, ID 는 FullName FNV-1a 해시 24비트 마스크). 파생 클래스는 다른 프로젝트(참조 어셈블리)의 메시지 베이스를 상속해도 속성만 붙이면 인식·등록된다. 생성 partial 선언부는 원본 접근성(`public`/`internal` 등)을 그대로 따른다.
- 수동 구현 지원: 생성기 없이 동일한 계약 형태(`IMessageSerializable<T>` 등)를 직접 구현·등록 가능. 수동 구현 시 헤더는 사용자가 직접 쓴다.
- 진단 (Legacy 기준, 동등한 검출 필요):
  - `MSGPROT001` 메시지 타입은 partial 필수
  - `MSGPROT002` 중첩 메시지의 컨테이닝 타입 partial 필수
  - `MSGPROT003` 요소 메시지는 계층에 루트 필수
  - `MSGPROT004` 루트 메시지의 부모가 루트일 수 없음
  - `MSGPROT005` ID 값 범위 초과
  - `MSGPROT006` 미지원 멤버 타입
  - `MSGPROT007` 메시지 속성 중복 (경고 — 상호 배타, 생성 건너뜀. Legacy에 없는 신규 진단. 3.0.0 종류 속성 통합 이후 단일 `[Message]`(`AllowMultiple = false`) 이라 발생 불가 — 이중 히스토리 보존 목록)
  - `MSGPROT008` 잘못된 GenericMessage 선언 (비메시지 구성 대상·미바운드 제네릭·ClassId 누락/중복/범위 초과(0 또는 2^24 이상 - 방치하면 모듈 이니셜라이저에서 `TypeInitializationException`)/컴파일 내 중복 선언/선언부가 생성 거부될 구성 - MSGPROT001·002·005·010·013·018 사유 전부. 방치하면 캐리러가 구현 없는 타입을 참조하는 CS0311 생성 코드 방출. 캐리러 방출 조건은 제네릭 게이트 판정(`TryGetRegisteredGenericWireMessageId`)으로 일원화하되 **거부는 이 컴파일 소스 선언 한정** — 메타데이터 전용 외부 어셈블리 선언은 원 컴파일의 게이트가 검증했고 크로스 어셈블리 중복은 ADR-0005 런타임 감지 계약을 따른다, KI-43)
  - `MSGPROT009` (삭제됨 — `MSGPROT008` 로 흡수)
  - `MSGPROT010` 메시지 타입 생성 불가 (추상 클래스·매개변수 없는 생성자 없음 — 포지셔널 레코드 등. Legacy에 없는 신규 진단)
  - `MSGPROT011` 멤버 대입 불가 (읽기 전용·초기화 전용 프로퍼티·읽기전용 필드 — 역직렬화 불가. Legacy에 없는 신규 진단)
  - `MSGPROT012` 멤버가 선언 타입으로 직렬화됨 (**경고** — 파생 메시지 타입이 있는 *구체* 메시지 베이스를 멤버 정적 타입으로 쓰면 파생 인스턴스의 추가 멤버가 예외 없이 유실. Legacy에 없는 신규 진단. **탐지 범위 제한**: 이 컴파일에 보이는 파생만 대상이라 파생이 다른 어셈블리에만 있는 베이스는 보고되지 않고, 메시지 루트의 와이어 멤버만 검사해 중첩 페이로드 클래스 내부의 베이스 멤버는 보지 않는다 — 분석기 한계로 Known-Issues KI-29 에 명문화)
  - `MSGPROT013` `MessageCategory` 값 범위 초과(0..15) — 방치하면 `& 0x0F` 마스킹으로 와이어 MessageId 가 달라져 다른 메시지와 ID 충돌(모듈 로드 실패) 또는 피어 오라우팅. Legacy에 없는 신규 진단
  - `MSGPROT014` 와이어 MessageId 중복 — 조립된 ID(flags+category+24비트 값)가 같은 두 메시지 타입. 방치하면 모듈 이니셜라이저 등록 충돌로 `TypeInitializationException`(어셈블리 로드 실패). Legacy에 없는 신규 진단
  - `MSGPROT015` 제네릭 구성 런타임 키 중복 — 서로 다른 두 제네릭 선언이 같은 (MessageId, ClassId) 조합을 쓰면 `RegisterGenericReaderInvoker` 가 모듈 이니셜라이저에서 충돌해 `TypeInitializationException`(어셈블리 로드 실패). Legacy에 없는 신규 진단
  - `MSGPROT016` FullName 해시 MessageId 충돌 — 24비트 해시가 같은 두 해시 ID 타입. 이름 변경·수동 id 할당(`[Message(id: …)]`) 전환으로 해결하게 안내(자동 재해시는 와이어 파손 위험으로 하지 않음)
  - `MSGPROT017` 자식 메시지 해시 0 — Child 위치의 FullName 해시가 0(예약)이면 거부. 이름 변경·수동 id 전환 안내
  - `MSGPROT018` `[Message]` 인자·종류 불일치 — `NonId` 에 id·category 인자 전달 또는 정의 밖 `MessageKind` 값. Legacy에 없는 신규 진단

## F6. 런타임 `MessageSerializer`

| API | 설명 |
| ----- | ------ |
| `RegisterHasIdMessage<T>()` / `RegisterNonIdMessage<T>()` | ID / NonId 등록 (델리게이트 오버로드 포함) |
| `RegisterType(Type)` | 리플렉션 기반 등록 |
| `Serialize<T>(T)` | 선언 타입 기준 제네릭 캐시 경로 (`byte[]`) — 런타임 타입 미참조 |
| `Serialize(object)` / `SerializeToWriter` | 런타임 타입 dispatch — 다형성(베이스 변수 + 파생 인스턴스) |
| `SerializePooled*` | ArrayPool 기반 결과 (`PooledBuffer`, Dispose 멱등) |
| `Deserialize<T>(...)` | 제네릭 역직렬화 |
| `Deserialize(byte[] \| Span \| Memory)` | 헤더 MessageId 기반 object 역직렬화 (Standalone/Group만, NonId 불가) |

계약 인터페이스: `IMessageSerializable<T>`, `IHasIdMessageSerializable<T>` (+`static uint MessageId`).

등록 캐시(`SerializerCache<T>`)는 타입별 1회 채워지며 **영구 실패 상태를 남기지 않는다** — 리플렉션으로 계약 멤버를 못 찾아도 캐시 초기화는 던지지 않고 null 로 남긴 뒤 사용·등록 지점에서 `InvalidOperationException` 으로 알린다(CLR 이 타입별로 영구 캐싱하는 `TypeInitializationException` 이 아님). 등록 전에 캐시가 먼저 초기화됐더라도 이후 델리게이트 등록이 캐시를 채워 복구한다. Prefill 발행은 `volatile` 플래그 + `Volatile.Write` 로 찢어진 상태(null·혼합 델리게이트)가 캐시에 고정되지 않는다(Known-Issues KI-11).

## F7. 성능 계약

핫 경로에서 다음 특성을 유지한다 (회귀 시 벤치마크로 확인):

- 제네릭 경로는 Dictionary lookup·박싱 없음 (정적 캐시).
- `ArrayPool` + 풀링 버퍼 (`SerializePooled` / `PooledBuffer`).
- Span 기반 읽기·쓰기, 문자열은 중간 `ToArray` 없이 디코딩.
- `decimal`은 무할당 경로.
- 생성 코드는 고정 크기 프리미티브 구간을 일괄 `EnsureCapacity`.
- 중첩 깊이 가드(쓰기·읽기 동일 상한)는 중첩 객체당 인라인 증감 2회뿐 — 할당·딕셔너리 조회 없음, 중첩 없는 flat 메시지 비용 0, 값 타입(구조체) 중첩은 계상하지 않음.
- 컬렉션 멤버 쓰기는 멤버 표현식을 **1회만** 평가해 로컬로 스냅샷한다(null 판정 포함) — 길이·루프 조건·인덱서가 각자 게터를 다시 부르지 않으며, `CollectionsMarshal` 유무·선언 타입(`T[]`·`List<T>`·`IList<T>`)과 무관하게 동일 규약이다(Known-Issues KI-26).
- writer 증설은 `long` 산술 + 배열 상한 clamp — 1GB 너머에서도 배증 여지를 유지해 성장 비용이 제곱(매 증설마다 정확 요구량 대여 + 전체 복사)으로 퇴보하지 않으며, 상한 초과 요구는 할당 시도 없이 `InvalidOperationException`(Known-Issues KI-7).
- flat 메시지(멤버 1~2개)는 Dictionary 할당 없음.

## F8. 호환성

- 타깃: `netstandard2.1` (+ `net6.0`) — Unity 호환.
- `ModuleInitializer` polyfill 포함.
- 테스트는 최신 런타임 멀티타깃 (Legacy 기준 `net8.0;net9.0`).

## F9. 패키지 구성

| 패키지 | 내용 |
| -------- | ------ |
| **MessageProtocol** | 앱용 단일 진입점: Core 런타임 + CodeGenerator 를 NuGet 의존성으로 함께 설치 |
| **MessageProtocol.Core** | 런타임 API 단독 |
| **MessageProtocol.CodeGenerator** | 생성기 단독 (고급·세분화 참조용) |

## F10. 검증 산출물

- 유닛 테스트: round-trip(타입 종류 × 멤버 조합) · 생성기 진단 · 등록/디스패치 — Legacy 50 테스트 동등.
- `CollectionsMarshal` 폴백 경로 실행 검증: `Test/MessageProtocol.NetStandardFixtures`(netstandard2.1 = Unity 호환 프로필)가 고속 경로 없는 생성 코드를 담은 어셈블리를 제공하고, Tests(net8.0/net9.0)가 그것을 참조해 **실행**으로 왕복·할당 가드(KI-17)·중첩 깊이 가드(KI-14/25)를 검증한다 — 이 저장소의 테스트 TFM 에는 `CollectionsMarshal` 이 항상 있어 폴백 생성 코드가 텍스트 단언에만 의존했던 공백을 채운다.
- 벤치마크: 직렬화 핫 경로 (BenchmarkDotNet).
- `Sandbox/MessageProtocol.Sandbox`: 실행 가능 인수 조건(왕복·디스패치·제네릭·깊이 가드·신뢰 경계 거부 등 42 시나리오, 통과 시 종료 코드 0). S14(2026-09-08)는 이형 바이트·위조 NonId 헤더·규격 밖 참조 태그의 진입 거부(KI-5·KI-36)를 인수 수준에서 고정한다. 별도의 콘솔 예제 프로젝트는 없다 — 최소 사용 예는 `README.md` 와 `Legacy/` 참조 구현이 담당한다.

## 범위 밖 (Legacy와 동일)

- 네트워크 전송 → DS_Communication
- RPC 디스패치·원격 호출 → DS_RPC
- 제네릭 메시지 `T` 의 비메시지(원시) 타입 인스턴스화, 디스패치 프레임 **경계를 넘는** 공유·순환 참조의 완전한 단일 인스턴스 복원(프레임 내부 공유·순환은 2.2.0 부터 복원 — [ADR-0004](../05-Decisions/ADR-0004-Generic-Message-Wire-Format.md)·Known-Issues KI-9 참고).

### 추후 재검토 후 구현 예정 (2026-09-09 등록)

MessagePack·MemoryPack 기능 비교(2026-09-09)에서 미지원으로 확인된 항목 중 아래 네 가지는 **추후 더 고려해본 후 구현할 예정**이다. 이 외의 미지원 기능(스키마 진화는 [ADR-0006](../05-Decisions/ADR-0006-No-Schema-Evolution.md) 으로 미지원 확정, 압축·Typeless·TypeScript 생성 등)은 여전히 범위 밖이다.

| 기능 | 현재 상태 | 구현 시 고려 사항 |
| ------ | ------ | ------ |
| ~~`Dictionary`·nullable 값 타입 등 멤버 타입 추가~~ | **구현됨 (3.4.0)** — `Dictionary<TKey,TValue>`·`HashSet<T>`·`T?` (F14, [ADR-0012](../05-Decisions/ADR-0012-collection-member-types.md)) | 결정적 순서(키 정렬)·개수 상한·정렬 가능 키를 계약으로 고정했다 |
| ~~컴팩트 정수 인코딩(varint)~~ | **구현됨 (3.4.0)** — `[VarInt]` 옵트인 (F15, [ADR-0011](../05-Decisions/ADR-0011-varint-integer-encoding.md)) | 와이어 형식은 기존 바이트 불변 + 옵트인 멤버만 가변. 지문에 `:varint` 토큰 |
| ~~스트리밍 I/O (`Stream`·`PipeWriter`·비동기)~~ | **부분 구현됨 (3.6.0)** — `IBufferWriter<byte>` 송신·`ReadOnlySequence<byte>`·`Stream` 수신(F17, [ADR-0014](../05-Decisions/ADR-0014-streaming-entry-points.md)). `PipeWriter`·비동기는 여전히 미지원 | 와이어 불변·프레임 길이 접두사 없음(호출자 소유 프레이밍). 비동기는 전송 계층의 비동기 표면과 함께 설계해야 한다 |
| 기존 인스턴스 역직렬화(Overwrite) | 미지원 — 항상 새 인스턴스 | API 수준 추가로 와이어 무영향. 오브젝트 풀링 서버의 역직렬화 무할당 경로 |

## Legacy 대비 재작성 변경점 (2026-08-31)

| 항목 | Legacy | 재작성 |
| ------ | -------- | -------- |
| 멤버 속성 동작 | `MessageIgnore`/`MessageInclude`가 전역 네임스페이스라 생성기가 못 찾아 **무효** | `MessageProtocol` 네임스페이스로 옮겨 실제 동작 |
| `IList<T>` + CollectionsMarshal | AsSpan 방출로 컴파일 에러 가능 | 선언 타입이 `List<T>` 일 때만 고속 경로 |
| 생성기 TFM | netstandard2.1 | netstandard2.0 (분석기 표준) |
| 수동 메시지 헤더 | 문서 미비 | 와이어 순서(헤더 바이트 → ID 3바이트) 기록 규칙 명문화 |
| 버전 | 1.0.1 | 2.0.0 (패키지 아이디 3종 유지) |

## F11. 메시지 계약 카탈로그 + 레이아웃 드리프트 검사 (라운드 2 · F01)

| 항목 | 스펙 |
| ----- | ---- |
| `MessageContract` | `readonly record struct` — MessageId·ClassId·Kind·Category·TypeName·LayoutFingerprint |
| `MessageCatalog.Snapshot()` | 선언된 계약 전체, `MessageId` 오름차순 고정. 단일 소스 = `MessageSerializer` 등록 테이블(두 번째 테이블 금지) |
| 지문 방출 | 생성기가 타입별 `public const string LayoutFingerprint = "<16 hex>";` |
| 지문 규격 | 정규 문자열(종류 키워드/멤버 순서/`타입표시:컬렉션형:제네릭인자` + 도달 그래프 섹션, 제네릭 선언은 `constructions:<ClassId>:<구성 타입 표시>[,…]` 쌍 추가) → SHA-256 앞 8바이트. ClassId 만이 아니라 (ClassId, 구성) 쌍을 넣으므로 재번호와 두 구성의 ClassId 맞교환(재배선)이 모두 드리프트다. 멤버 **이름**은 와이어 값이 아니므로 정규 문자열에 들어가지 않는다. [ADR-0010](../05-Decisions/ADR-0010-Layout-Fingerprint.md) |
| 드리프트 게이트 | `Test/MessageProtocol.Tests/Contracts/message-catalog.json` 골든과 `Snapshot()` 직렬화가 정확히 일치해야 통과, 불일치 메시지는 MessageId·필드를 명시 |
| 스냅샷 갱신 | `scripts/update-contract-snapshot --update` (콘솔 프로젝트 `Test/MessageProtocol.ContractSnapshot`, `--assembly` 로 계약 어셈블리 로드). 테스트 어셈블리 출처: `Test/MessageProtocol.Tests` (NetStandardFixtures 포함) |
| `Verify(expected)` | 차이 목록 반환, **예외 없음**. `expected` 는 선언 계약의 권위다 — 여기 없는 등록은 차이, 같은 MessageId 가 두 번 있으면 그 자체가 오류 줄(조용한 last-wins 금지). 런타임 핸드셰이크는 범위 밖 |
| 카탈로그 범위 | 선언된 계약(= 지문 상수 보유 = 생성 `[Message]` 타입)만. 런타임 `RegisterType` 손수 타입·NonId 제외. 제네릭 메시지는 **구성 등록이 있는** open 정의 1행(ClassId 0)으로 포함되고, 닫힌 구성은 같은 MessageId 를 공유해 별도 행이 없다 — 구성의 `(ClassId, 구성 타입)` 쌍(선언부·**같은 컴파일 단위의** 별도 캐리어에 붙은 `[GenericMessage]` 전체)도 정의 지문에 들어가므로 같은 어셈블리 안의 구성 레이아웃·번호 재번호·재배선 드리프트가 함께 게이트된다. **다른 어셈블리(다른 컴파일)에 붙은 캐리어는 선언 어셈블리의 지문에 들어가지 않는다** — 그 재번호는 이 게이트가 잡지 못하므로 런타임 `GetGenericClassId` 맵 대조로 확인해야 한다(아래 한계). 구성 선언이 없는 제네릭 선언은 행이 없다 |
| 중복 MessageId 제네릭 선언 | 행 키가 MessageId 하나이므로 **서로 다른 두 제네릭 선언이 같은 MessageId 를 쓰면 한 행만 남는다** — 먼저 등록한 정의가 행을 차지하고 그 선택은 모듈 초기화 실행 순서에 의존한다(ADR-0010 §6 이 피하려던 순서 의존이 이 조합에서만 되살아난다). 행이 아닌 정의는 카탈로그·드리프트 게이트 밖이고, `MessageFrame.FormatDump` 는 그 정의의 프레임도 행이 가리키는 정의의 이름으로 인쇄한다. 생성기는 이 중복을 진단하지 않는다 — 가드로 승격하면 지금 컴파일되는 조합(같은 MessageId·다른 ClassId)이 빌드 실패가 되므로 **파괴적 변경**이고 별도 ADR 결정이 필요하다 |

지문이 강제하는 것: 멤버 순서/타입 변경·필드 삭제/추가·제네릭 구성 ClassId 재번호·두 구성의 ClassId 재배선 → 지문 변화(골든 테스트 실패). 와이어 동일 리팩터링(주석·메서드 추가·멤버 이름 변경·필드↔프로퍼티) → 지문 불변. 이 동작 차이는 테스트가 고정한다.

지문의 범위 한계(MP-ARCH-013): 지문을 만드는 생성기는 **자기 컴파일 단위**에서 보이는 `[GenericMessage]` 만 모은다. 선언 어셈블리 A 와 캐리어만 둔 어셈블리 B 로 나뉜 구성에서 B 의 캐리어 ClassId 를 바꾸면 B 의 런타임 등록은 바뀌지만 A 의 `LayoutFingerprint` 상수·DLL 은 그대로다 — 크로스 어셈블리 재번호는 이 게이트의 대상이 아니다. 실측(2026-11-29 라운드 5): A 지문 `f7e77ffff5f01c96`·A.dll md5 `debf59a192df0cd6916ff18aea2c1768` 이 B 캐리어 ClassId 5→6 에서 불변이고 `GetGenericClassId<Envelope<Foo>>()` 만 5→6 으로 바뀌었다. 그 조합은 두 어셈블리의 런타임 ClassId 맵을 대조해 확인한다.

## F12. 기존 인스턴스 역직렬화 (라운드 2 · F02)

| 항목 | 스펙 |
| ----- | ---- |
| 공개 API | `MessageBufferReader.DeserializeInto<T>(T target)` · `MessageSerializer.TryDeserializeInto<T>(ref reader, T target, out string? error)` · `MessageSerializer.RegisterPopulate<T>(TypedPopulateRefAction<T>)` — 모두 신규 |
| 완전 덮어쓰기 | 와이어가 `null` 로 표시한 참조형 멤버는 `null`. 이전 페이로드의 값이 남으면 실패(테스트가 잔존 0 을 고정). 와이어에 없는 멤버(`[MessageIgnore]`·비와이어 프로퍼티)는 반대로 **이전 값 유지** — 재사용 경로가 건드리지 않는다 |
| 컬렉션 | 기존 `List<T>` 인스턴스는 `Clear()` 후 재사용(인스턴스 동일성 유지·재할당 0), 배열·비(非)`List` 구현은 교체. 중첩 객체는 항상 새 인스턴스 |
| 가드 재사용 | 헤더 검증(타입 불일치·제네릭 ClassId)은 생성 코드 `__ReadPayloadHeader_<suffix>` 한 곳에서 `Deserialize` 와 재사용 경로가 공유. NonId 잔여 바이트 규칙도 동일 규칙·동일 문구 — 별도 검증 구현 금지 |
| 실패 계약 | 헤더 거부 → `target` 불변. 헤더 통과 후 실패 → 부분 반영(롤백 없음), 리더 위치는 진행되지 않음. `false` 후 재사용은 재작성 필요. **`false` 는 프레임 거부 전용**이다 — 프레임 절단(빈 중첩 프레임·짧은 id/제네릭 헤더)은 와이어 결함이므로 `InvalidDataException` 으로 분류되어 `false` 로 남고, 손수 populate 델리게이트가 `ArgumentException` 을 던지면 프레임 거부로 삼키지 않고 `InvalidOperationException`(`populate delegate for … failed: …`)으로 드러낸다(MP-ARCH-010·014) |
| 델리게이트 테이블 | `SerializerCache<T>.Populate`(volatile) + `SerializerCachePrefill<T>.Populate`. 생성 `[ModuleInitializer]` 가 `RegisterPopulate` 를 호출한다. `SerializerCache<T>` 정적 생성자의 리플렉션 대체 경로는 Serialize·Deserialize·MessageId 만 채우고 **populate 는 채우지 않는다** — 손수 구현 타입은 `RegisterPopulate` 를 직접 호출해야 재사용할 수 있다. `RegisterPopulate` 는 다른 등록 API 와 **순서 무관** — 델리게이트 등록이 나중에 와도 이미 등록한 populate 를 덮어쓰지 않는다(MP-ARCH-006) |
| 성능 | 새 인스턴스 경로(`Deserialize<T>`)에 분기 1회(델리게이트 null 검사), 대상 할당 0 유지. 루트 재사용 시 신규 루트 인스턴스 할당 0(`GC.GetAllocatedBytesForCurrentThread` 로 측정) |
| 범위 밖 | 값을 되돌리는 롤백(그래프 사본 필요), 닫힌 제네릭 구성(모듈 이니셜라이저 없음 → `InvalidOperationException`), 값 타입 루트, 런타임 핸드셰이크 |

측정·검증: `Test/MessageProtocol.Tests/Reuse/DeserializeIntoTests.cs` 19건 — 덮어쓰기(중첩·컬렉션·문자열), `[MessageIgnore]` 멤버 이전 값 유지, List 인스턴스 재사용, 새 인스턴스 경로와 바이트 동일, 다른 타입 프레임 거부 후 target 불변, 잘린 프레임 거부(리더 미진행), **중첩 런타임 디스패치의 모든 절단 길이 스윕(CommandEnvelope·SharedDispatchConcreteHost → `false`, 예외 누출 0)**, **`DeserializeFromReader` 의 짧은 id/제네릭 헤더 → `InvalidDataException`**, NonId 잔여 바이트 가드, populate 미등록 타입 거부, 닫힌 제네릭 구성 거부, null target, `TryDeserializeInto` 구성 오류 예외, populate 델리게이트의 `ArgumentException` 이 구성 오류로 드러나는지, `RegisterPopulate` 손수 타입 재사용·다른 델리게이트 중복 등록 예외, `RegisterPopulate`↔델리게이트 등록 양방향 순서, 할당 0. 이빨 확인: `Clear()` 재사용 분기를 `new List<T>` 로 되돌리면 `Reuse_Clears_And_Refills_An_Existing_List_Instance` 와 `Reuse_Allocates_No_New_Root_Instance` 가 실패하고, `populate ?? 기존 값` 을 `populate` 로 되돌리면 `RegisterPopulate_Before_Delegate_Registration_Keeps_The_Registered_Populate` 가 실패한다(반대 순서는 통과). 와이어 절단을 다시 `ArgumentException` 으로 되돌리면 위 스윕·`DeserializeFromReader` 테스트가 실패한다(라운드 5 되돌림 프로브).

## F13. 프레임 판독·비예외 검증·덤프 (라운드 2 · F05)

| 항목 | 스펙 |
| ----- | ---- |
| 역함수 | `MessageWireFormat.TryReadKind`·`TryReadCategory`·`TryReadMessageId`·`TryReadClassId`·`TryReadHeader` — 헤더 바이트만 사용, 전부 무예외 `bool`. 카테고리는 생성기 쪽에 enum 이 없어 raw 니블(`byte`)로 돌려준다 |
| `MessageFrame.TryPeek` | `FrameHeader(uint? MessageId, uint ClassId, MessageKind Kind, MessageCategory Category, int PayloadOffset, int PayloadLength)`. `PayloadOffset` 1=NonId·4=ID·7=제네릭. 실패 시 `false` + 사유, 예외 없음 |
| `MessageFrame.TryValidate` | **대상 타입이 필요 없는 규칙만**: 헤더 존재·flag 니블이 단일 정의 종류·종류별 헤더 바이트 완비 — `TryPeek` 과 같은 헤더 규칙을 헤더 출력 없이 적용한 것이다. payload 길이는 별도 불변식이 아니다(프레임이 담은 만큼이 길이). 타입 대조(KI-5)와 payload 규칙(KI-36)은 대상 타입이 있어야 판정되므로 `Deserialize` 계열에 남는다 — 그 디코딩 부품은 `MessageWireFormat` 한 곳에서 공유한다(디스패치 라우팅도 같은 해독기 사용) |
| `MessageFrame.FormatDump` | 2줄 고정: 헤더 요약(종류·카테고리 숫자·MessageId+타입 이름 — 선언 계약이 아니면 `(not a declared contract)`, 미등록이면 `(unregistered)`, NonId 는 `none (NonId frame)`·제네릭 classId·payload 위치/길이) + hex 32바이트 미리보기(`… (+N byte(s))`, payload 없으면 `hex (no payload)`). hex 는 payload 원문이므로 외부 공유 전에 민감 값 노출을 검토한다. 깨진 입력은 `frame N byte(s) \| unreadable: <사유>` 한 줄 |
| 무예외 계약 | 깨진 입력 100케이스 무작위 루프 + 실제 프레임의 모든 잘림 길이에서 예외 0 (테스트로 고정) |

검증: `Test/MessageProtocol.Tests/Frames/MessageFrameTests.cs` 12건 — 정상(Standalone·NonId·제네릭)·카테고리 니블·실패 5형태(빈/짧은/제네릭 잘림/flag 니블 오류 2종)·잘림 루프·헤더만 있는 ID 프레임 허용·덤프 골든 3종·디스패치 전용 등록 표기·깨진 입력 100케이스. 이빨 확인: `TryPeek` 이 해독한 `headerSize` 를 무시하도록 되돌리면 6건이 실패한다. `TryValidate` 에 payload 길이 불변식을 다시 넣으면 `Validate_Accepts_A_Header_Only_Id_Frame_Because_Payload_Rules_Need_A_Type` 가 실패한다.

## F14. 컬렉션·널러블 멤버 타입 (MP-F08 · 3.4.0)

| 항목 | 스펙 |
| ----- | ---- |
| 와이어 레이아웃 | `Dictionary<TKey,TValue>?` = `int32 count`(`-1`=null) + (key,value) 쌍들, `HashSet<T>?` = `int32 count`(`-1`=null) + 요소들, `T?` = `byte tag`(0=null, 1=값) + 값 payload |
| 결정적 순서 | **계약** — dictionary 엔트리는 키 오름차순, set 요소는 오름차순. 비교자는 `string` 이면 `StringComparer.Ordinal`, 그 밖에는 `Comparer<T>.Default`. **삽입 순서에 의존하지 않는다** |
| 정렬 불가 키 | `IComparable<T>` 미구현 타입·배열 키는 컴파일 타임 **`MSGPROT022`**(Error) |
| 비교자 동률 | 서로 다른 두 키가 비교자 기준 동일하면 쓰기에서 `InvalidOperationException` (순서가 결정적이지 않음을 조용히 감추지 않는다) |
| 중복·역순 | 읽기: **거부** — 엔트리를 직전 키/요소와 같은 비교자로 비교해 `>= 0`(중복 또는 내림차순)이면 `InvalidDataException`. 쓰기가 이미 만들 수 없는 프레임이므로 조용히 덮어쓰지 않는다(audit MP-ARCH-016, 3.6.3 · ADR-0012 §2). 비용은 엔트리당 비교 1회 |
| 지원 컨테이너 | **구체** `Dictionary<,>`·`HashSet<>`·`Nullable<T>` 만. `IDictionary<,>`·`ISet<>`·`SortedDictionary<,>`·사용자 컬렉션은 종전대로 `MSGPROT006` |
| 개수 상한 | `MessageBufferReader.DefaultMaxCollectionLength = 1_000_000`. 컬렉션 경로(`Dictionary`·`HashSet`·`T[]`·`List<T>`)가 `ReadCollectionLength()` 로 접두사를 읽어 **할당 전에** 초과를 `InvalidDataException` 으로 거부. 리더 단위 조정: `new MessageBufferReader(buffer, maxNestingDepth, maxCollectionLength)` · `MaxCollectionLength`. 배열·List 소급은 3.6.3 의 **의도된 동작 변경**(audit MP-SEC-002 — 상한 초과 프레임만 거부되고 정상 프레임 바이트는 불변). **예외**: 원소가 1바이트 고정인 `byte`/`sbyte` 컬렉션은 `ReadFrameBoundedCollectionLength()` 로 읽어 상한을 적용하지 않는다 — 이 멤버가 `개수 > Remaining` 을 직접 `EndOfStreamException` 으로 거부하므로 프레임 잔여 바이트가 상한이다(3.6.4, 경계 검사 3.6.5). `Memory<byte>`/`ReadOnlyMemory<byte>` 멤버는 미지원(`MSGPROT006`) |
| 남은 버퍼 대조 | `count × (키 최소 + 값 최소) > Remaining` → `EndOfStreamException`. 합이 0 이면 컴파일 타임 `MSGPROT021` |
| 참조·널러블 키 null | 읽기에서 `InvalidDataException` (값 타입 널러블 키는 태그 `0`) |
| 깊이 가드 | dictionary/set value 로 자기 자신을 참조하는 struct 는 기존 중첩 깊이 가드가 감싼다(200단계 사슬 → `InvalidOperationException`, 스택 오버플로 없음) |
| 지문 | 컬렉션형 토큰 `dictionary`/`set`/`nullable`, 제네릭 인자 = dictionary `키+값`·set 요소·nullable underlying. 기존 지문 불변(이 타입들은 3.3.x 에서 MSGPROT006 이라 지문에 없었다) |
| 버전 | **3.4.0 (minor)** — 기존에 컴파일되던 메시지의 바이트·지문이 전부 불변 |

검증: `Test/MessageProtocol.Tests/CompositeMemberTests.cs` 32건 (메서드 기준) + 픽스처 `CompositeFixtures.cs`(170~179). 삽입 순서 무관 동일 바이트, 키 오름차순 바이트 단언, Ordinal 문자열 순서, null vs 빈 구분, **중복·역순 프레임 거부**(중복 키, 내림차순 키, Ordinal 기준 역순 문자열, 중복 요소, 내림차순 요소 — 5건)와 정상 프레임 수용(1건), 기본/가변 개수 상한(배열·List 포함 `[Theory]` 2건 + 기본 상한 초과 배열 1건), 비교자 동률 예외, `MSGPROT022`(비교 불가 키·배열 키)·`MSGPROT006`(인터페이스 멤버) 진단, 자기참조 60단계 왕복·200단계 거부, **생성 코드 되돌림 프로브**(`generated_read_code_enforces_the_ascending_contract` — 방출 텍스트에서 순서 비교를 지우면 실패).

## F15. varint 정수 인코딩 (MP-F09 · 3.4.0)

| 항목 | 스펙 |
| ----- | ---- |
| 대상 | `[VarInt]` 를 붙인 `int`/`uint`/`long`/`ulong` 멤버만. 미부여 멤버·미부여 메시지는 **바이트 단위로 종전과 동일** |
| 부호 처리 | 부호 있는 정수는 **ZigZag** 후 base-128(`0→0, -1→1, 1→2, -2→3`), 부호 없는 정수는 그대로 base-128 |
| 바이트 상한 | `int`/`uint` 최대 5바이트(마지막 바이트 하위 4비트만), `long`/`ulong` 최대 10바이트(마지막 바이트 하위 1비트만) |
| 손상 거부 | 값 폭 초과 비트 또는 마지막 허용 바이트의 계속 비트 → `InvalidDataException`, 절단 → `EndOfStreamException` |
| 지원 밖 타입 | `[VarInt]` 를 enum·`short`·`decimal`·`string` 등에 붙이면 컴파일 타임 **`MSGPROT023`**(Error) — enum 은 암묵 확장하지 않는다 |
| 지문 | 옵트인 멤버의 멤버 토큰 뒤에 `:varint` 추가. 기존 지문 불변 |
| 카탈로그 노출 | 생성 `public const string WireLayout = "Name:Type:varint|fixed;…"` + `MessageCatalog.GetWireLayout(uint messageId)`(미등록 `null`). `MessageContract` 스키마는 불변 |
| 하한 계산 | `GetMinimumElementWireSize` 는 varint 멤버를 **1바이트**로 센다(합법 프레임 거부 방지) |
| 버전 | **3.4.0 (minor)** — 옵트인이라 기존 프레임·지문 불변. `[VarInt]` 를 쓴 메시지 프레임은 3.3.x 가 해석할 수 없지만 그런 메시지 자체가 3.4.0 에서 처음 생긴다 |

와이어 예 — `VarIntMessage`(Small/Negative/Unsigned/Long/ULong varint + Fixed 고정폭): 전부 0 이면 `4(헤더)+1+1+1+1+1+4 = 13`바이트, `Small=1` 은 `0x02`, `Small=64` 는 `0x80 0x01`, `Unsigned=300` 은 `0xAC 0x02`, `ULong=ulong.MaxValue` 는 `FF`×9 + `0x01`.

검증: `Test/MessageProtocol.Tests/VarIntTests.cs` 17건 — 1바이트 폭·64 경계·ZigZag 부호·비부호 직접 인코딩·미부여 멤버 고정폭·경계 왕복·10바이트 최대·중첩 구조체 상속·5/10바이트 오버플로 거부·절단 `EndOfStreamException`·`WireLayout` 노출·지문 변화(varint vs 고정폭, int vs long)·`MSGPROT023`(string·enum).

## F16. 다중 프로토콜 스코프 (MP-F10 · 3.5.0)

한 프로세스에서 서로 다른 프로토콜(모듈)이 각자의 MessageId 공간을 독립적으로 쓰는 표면. 기본 스코프는 종전 동작과 100% 동일하다.

| 항목 | 스펙 |
| ----- | ---- |
| 표면 | `ProtocolScope`(등록·디스패치 테이블 7개 소유) · `MessageProtocolId` · `[assembly: MessageProtocolScope("id")]` · `ProtocolScopeMismatchException` |
| 기본 스코프 | `MessageSerializer.*` 전부 `ProtocolScope.Default` 위임(구현 1개). 시그니처·바이트·지문·카탈로그·골든 **전부 불변** |
| 격리 | 같은 wire `MessageId` 라도 스코프가 다르면 다른 CLR 타입으로 해석. object 디스패치는 호출 스코프의 테이블만 본다 |
| 타입 소유권 | 한 CLR 타입 = 한 스코프. 두 번째 스코프가 등록하면 `ProtocolScopeMismatchException` + **`MSGPROT101`**, 발행 없음(타입·writer·reader·id 표·소유 맵 되돌림) |
| 교차 스코프 프레임 | 디스패치 키가 없고 같은 wire id 를 가진 **유일한** 다른 스코프가 있으면 `ProtocolScopeMismatchException` + **`MSGPROT102`**(두 프로토콜 이름 포함). 예외는 `KeyNotFoundException` 파생이라 기존 catch 계약 유지 |
| 와이어 | **불변.** 프로토콜 태그를 싣지 않는다 — 프레임은 자기 프로토콜을 말하지 않고, 어느 스코프로 읽을지는 수신 측이 정한다 |
| 생성기 | `[assembly: MessageProtocolScope("billing")]` 가 있으면 그 어셈블리의 등록 호출을 `ProtocolScope.For("billing").Register…` 로 **호출 지점에 인라인**(모듈 이니셜라이저 순서 무관). 어트리뷰트가 없으면 종전과 **바이트 단위 동일**한 `MessageSerializer.Register…` |
| 잘못된 id | 빈/공백 id 는 컴파일 타임 **`MSGPROT024`**(Error) + 기본 스코프 폴백(로드 시점 예외 금지) |
| 지문 | 레이아웃 지문은 스코프와 무관하게 같다(스코프는 와이어에 없으므로) |
| 제네릭 ClassId | 생성된 `Serialize`/`Deserialize` 의 ClassId 조회·대조가 **그 어셈블리의 스코프**를 쓴다(`ProtocolScope.For("billing").GetGenericClassId<T>()`, 기본 스코프는 종전 리터럴). 기본 스코프를 읽으면 스코프 어셈블리에서 쓰기는 ClassId 0 으로 즉사하고, 읽기 기대값 0 이 KI-5 대조 게이트를 휴면시킨다. 미등록 구성·미등록 타입 안내 문구도 그 스코프를 지목한다 |
| 카탈로그 | `Snapshot(scope)`·`Verify(expected, scope)`·`ProtocolIds()` 추가. `Snapshot()`·`Verify()` 는 기본 스코프. `MessageContract` 6필드·골든 스키마 불변 |
| 버전 | **3.5.0 (minor)** — 추가형·옵트인. 파괴적 요소 없음 → 마이그레이션 불필요 |

검증: `Test/MessageProtocol.Tests/ProtocolScopeTests.cs` 17건 — 런타임 방출 어셈블리 3개가 같은 wire id(`0x207EA610`)를 각자 등록해 다른 타입으로 해석, 교차 스코프 프레임 거부(`MSGPROT102`), 타입 소유 충돌(`MSGPROT101`)+상태 불변, **다른 스코프**에서 관측하는 클레임 해제, 스코프별 카탈로그·기본 카탈로그 불변, 생성기 방출문 대조(`ProtocolScope.For(…)` vs `MessageSerializer`, 제네릭 ClassId 조회 포함), 지문 스코프 무관, `MSGPROT024`, 스코프 제네릭 구성 왕복, 같은 선언의 다른 구성 ClassId 거부(KI-5), 두 스코프가 함께 소유한 id 의 미등록 처리, 위임 표면(`SerializePooled`·`SerializeToWriter`·`DeserializeExact`·`DeserializeFromReader`), 리플렉션 등록 오버로드의 스코프 발행, 스코프를 지목하는 미등록 안내. 기존 482건 회귀 0(총 499, net8.0·net9.0 각각). 되돌림 프로브 4건(ClassId 조회·클레임 해제·다중 소유 가드·안내 문구)이 각각 해당 테스트만 실패시킨다.

## F17. 스트리밍·시퀀스 기반 무복사 경로 (MP-F03 · 3.6.0)

완결 버퍼(`byte[]`/`Span`/`Memory`) 없이 대용량 프레임을 주고받는 동기 진입점. **와이어·카탈로그·지문·기존 경로 바이트 불변**([ADR-0014](../05-Decisions/ADR-0014-streaming-entry-points.md)).

| 항목 | 스펙 |
| ----- | ---- |
| 송신 표면 | `MessageSerializer.Serialize<T>(T, IBufferWriter<byte>)` · `Serialize(object, IBufferWriter<byte>)`(원자적) · `MessageBufferWriter.Create(IBufferWriter<byte>, int maxNestingDepth = 64)` · `IsStreaming` · `Complete()`(저수준) |
| 송신 계약 | **두 경로, 두 계약.** ① `MessageSerializer.Serialize(…, IBufferWriter<byte>)` 는 payload 를 `ArrayPool<byte>` 스크래치에 먼저 직렬화하고, 성공한 뒤 완성 프레임을 `IBufferWriter<byte>.Write` **한 번**으로 복사한다 — 실패하면 sink 에 **아무 바이트도 남지 않는다**(원자적). ② `MessageBufferWriter.Create(sink)` 는 `Write*` 가 `IBufferWriter<byte>.GetSpan` 청크에 직접 쓰고 청크가 차는 대로 커밋하므로 **부분 프레임이 남을 수 있다** — 프레임 경계는 호출자 소유이므로 호출자가 그 프레임을 통째로 폐기하고 다음 프레임을 이어 쓴다. `Complete()` 는 멱등이고 `Dispose()` 는 미커밋 꼬리만 폐기한다(멈추지 않은 커밋은 남는다). ②에서 `Complete()` 후 쓰기는 `InvalidOperationException` |
| sink 모드 비지원 표면 | `WrittenSpan`·`Capacity`·`GetSpan`·`Advance`·`PatchInt32`·`ToArray`·`ToPooledBuffer` → `NotSupportedException`(프레임 버퍼 전용 표면). 길이 되돌림 패치가 필요한 호출자는 기존 `byte[]` 경로를 쓴다 |
| 수신 표면 | `Deserialize<T>(ReadOnlySequence<byte>)` · `Deserialize(ReadOnlySequence<byte>)` · `TryDeserialize<T>(seq, int frameLength, out T, out long bytesNeeded)`(+object) · `DeserializeFromStream<T>(Stream[, int frameLength])`(+object) · `MessageStreamReader(Stream, bool leaveOpen = false, int initialCapacity = 256)` |
| 무복사 | 단일 세그먼트 시퀀스는 `First.Span` 을 그대로 읽는다(코드 경로 속성 — 반환 바이트·할당은 다중 세그먼트와 구별되지 않으므로 공개 관측 계약이 아니다). 다중 세그먼트는 `ArrayPool` 로 **정확히 한 번** 선형화 후 반환. 스트림은 정확히 `frameLength` 만큼만 `Read` |
| 프레이밍 | **호출자 소유** — 길이 접두사 없음. `frameLength` 인자가 계약이고, 생략형(`DeserializeFromStream<T>(Stream)` = EOF 까지, `Deserialize<T>(ReadOnlySequence)` = 시퀀스 전체)은 "이미 한 프레임으로 잘려 있다"는 호출자 주장을 받는다 |
| 부분 읽기 | `DeserializeStatus.NeedMoreData` + `bytesNeeded`/`NeededBytes` — **파싱을 시작하지 않고** 도착분을 보존한다. 예외로 흐름 제어하지 않는다. `frameLength` 가 상한(`2146435071`) 초과·0 이하면 `ArgumentOutOfRangeException`(호출자 오류)이라 `bytesNeeded` 는 항상 상한 안이다. `MessageStreamReader` 는 닫힌 스트림(EOF)도 `NeedMoreData` 로 보고한다 — EOF 와 지연을 구별하지 못하므로 전송 계층의 종료 신호가 판별 수단이다 |
| 실패 분류 | 기존 진입 분류 유지 — 빈 입력 `ArgumentException`, 프레임 중간 EOF `EndOfStreamException`, 손상·헤더 불법·NonId 잔여 `InvalidDataException`. `NeedMoreData` 는 "아직"이고 나머지는 "틀렸다" |
| 생성기 | 모든 메시지에 `Serialize({T}, IBufferWriter<byte>)`·`Deserialize(ReadOnlySequence<byte>)` 오버로드 추가 방출. 본문은 기존 `SerializerCache<T>` 델리게이트 호출이라 와이어 생성 로직은 여전히 한 곳 |
| 할당 실측 | 1MB payload, 풀 더운 상태: **미리 확보한 sink**(`ArrayBufferWriter<byte>(1MB + 4096)`)로 보내는 원자적 경로 **0바이트**(스크래치 rent/return 만), 기존 `byte[]` 경로 1,048,816바이트, sink 를 기본 크기로 새로 만들면 그 sink 자체 성장분 4,194,384바이트(목적지 할당 — 라이브러리 아님). 세 경우 프레임 바이트 동일 |
| 범위 밖 | `PipeWriter`·비동기(`ReadAsync`/`WriteAsync`) — 반환 타입·취소·타임아웃 계약을 전송 계층과 함께 정해야 한다 |
| 버전 | **3.6.0 (minor)** — 순수 추가형 |

검증: `Test/MessageProtocol.Tests/StreamingSerializationTests.cs` 25건 — 원자적 송신 **실패 시 sink 0바이트**(청크 경계를 넘긴 뒤 strict UTF-8 실패·generic/object/생성 오버로드 3경로), 저수준 writer 가 **부분 프레임을 남기고** 호출자가 경계에서 폐기한 뒤 다음 프레임이 정상 파싱됨, sink/byte[] 바이트 동일, 1MB 할당 0, `frameLength` 상한 초과 `ArgumentOutOfRangeException`, 단일·다중 세그먼트(세그먼트 경계 프레임 포함), `NeedMoreData`(시퀀스·스트림·`MessageStreamReader`)와 부분 도착분 보존, `frameLength` 불일치 `InvalidOperationException`, 스트림 EOF `EndOfStreamException`, NonId 잔여·잘린 프레임 `InvalidDataException`, sink 모드 `NotSupportedException` 7종, `Complete` 후 쓰기, 생성기 방출 오버로드 골든 + 그 오버로드의 실제 왕복. 되돌림 프로브: 원자적 송신을 sink 모드(`Create(bufferWriter)`+`Complete`)로 되돌리면 `Streaming_serialize_leaves_the_sink_untouched_when_serialization_fails` 가 실패한다(실측).

## F18. 생성기 IDE 경험 — 진단 위치·메시지 (MP-F07 · 3.6.0)

진단이 "무엇이 틀렸다"에서 "어디를 어떻게 고쳐라"로 이동한다. 공개 런타임 표면·와이어·생성 코드 불변.

| 항목 | 스펙 |
| ----- | ---- |
| 위치 정밀화 | `MSGPROT005`(id 범위)·`MSGPROT013`(카테고리 범위)·`MSGPROT018`(인자 불일치) → `[Message]` 의 **해당 생성자 인자**(이름 인자 `id: …` 포함, 속성 위치는 은닉 못 찾을 때 플백). `MSGPROT001` 은 타입 식별자, `MSGPROT002` 는 부분이 아닌 **컨테이닝 타입**(고쳐야 할 곳)을 지목한다 |
| 메시지 | `MSGPROT001`/`MSGPROT002` 가 수정 방법(`partial` 수정자·컨테이닝 타입 이름)을 문장으로 지시한다. 나머지 진단 메시지·ID·심각도 불변 |
| 위치 불변 진단 | `MSGPROT003`·`004`·`006`·`010`·`011`·`014`·`015`·`016`·`017`·`019`·`020`·`021`·`022`·`023`·`024` 는 종전 위치 그대로(기존 진단 테스트 19건 골든 유지) |
| 카탈로그 골든 | 신규 테스트가 `AnalyzerReleases.Shipped.md`+`AnalyzerReleases.Unshipped.md` 의 `Rule ID \| Category \| Severity` 행과 descriptor 표(리플렉션)를 대조한다 — "Removed Rules" 행은 살아있는 규칙으로 요구하지 않는다. **등재 수 정정: 19종이 아니라 22종**(Shipped 16 + Unshipped 6) |
| CodeFixProvider | **미도입(검토 후 기각)** — `Microsoft.CodeAnalysis.Workspaces.Common` 의존성이 생기고 분석기 패키지에 IDE 전용 어셈블리가 추가된다. Unity 6.0 LTS(Roslyn 4.3) 에서의 로드·배포 리스크가 의존성 부담 대비 이득(퀵픽스)보다 크다. 위치·메시지 개선이 같은 목표를 의존성 0으로 달성하며, 후속 후보로 남긴다 |
| Incremental generator | **이미 전환됨** — `MessageCodeGenerator` 는 `IIncrementalGenerator` + `ForAttributeWithMetadataName` 파이프라인이다. 전환 작업 없음 → 지원 SDK/Roslyn 최소 버전 영향 없음(현행 `RoslynAnalyzerApiVersion` 4.3.0 유지) |
| 버전 | **3.6.0 (minor)** — 진단 위치·메시지 추가형, 생성 코드 바이트 불변 |

검증: `Test/MessageProtocol.Tests/GeneratorIdeExperienceTests.cs` 8건 — MSGPROT001/002/005(위치·이름 인자)/013/018/006 의 **스쿼글 텍스트**(`Location.SourceTree` 의 span 문자열)와 수정 지시 문장, 카탈로그-릴리스 노트 대조. 기존 `GeneratorDiagnosticTests` 19건 회귀 0(Id 기반 단언이라 위치 변경과 무관). 되돌림 프로브: 위치 계산을 종전 타입 `Location` 으로 되돌리면 스쿼글 텍스트 단언 5건이 실패하고, descriptor 를 릴리스 노트에 올리지 않으면 카탈로그 테스트가 실패한다.

## F19. Unity 배포 산출물 — link.xml·IL2CPP 보존 (MP-F04 · 3.6.1)

생성 코드는 모듈 초기화자의 **정적 메서드 참조**로 등록되므로 링커가 보존하지만, `MessageSerializer.RegisterType`·`ProtocolScope.RegisterType`·`SerializerCache` 의 `CreateDelegate`·`RegisterAssembly` 는 **리플렉션**이라 링커가 호출 관계를 보지 못한다. 관리 스트리핑(Medium/High)·IL2CPP 에서 이 멤버가 잘리면 컴파일은 통과하고 **첫 패킷에서** `MissingMethodException`·`KeyNotFoundException`·`TypeInitializationException` 이 난다. 결정·대안: [ADR-0015](../05-Decisions/ADR-0015-unity-link-xml-artifact.md).

| 항목 | 스펙 |
| ----- | ---- |
| 패키지 산출물 | `MessageProtocol`·`MessageProtocol.Core` nupkg 에 `unity~/link.xml` 동봉(정본 `Source/MessageProtocol/link.xml`). 내용은 `<assembly fullname="MessageProtocol.Core" preserve="all" />` 한 줄 — 리플렉션 폴백은 필요한 멤버를 정적으로 알 수 없어 어셈블리 전체 보존이 유일한 안전 최소. `preserve` 를 **명시**한다(생략 = 전체 보존이라는 암묵 규칙에 기대지 않는다) |
| 폴더 규약 | `unity~` — 끝 `~` 폴더는 Unity 애셋 파이프라인이 임포트하지 않는다. 소비자가 **`Assets/<폴더>/link.xml`** 로 복사해 쓰는 데이터다. Unity 는 `Assets/` 아래에서 이름이 정확히 `link.xml` 인 파일만 읽으므로 복사할 때 이름을 바꾸지 않는다. 디렉터리가 다르면 기존 `link.xml` 과 공존하며 Unity 가 병합한다 |
| 소비자 매니페스트 | `Test/MessageProtocol.UnityLink` (net8.0 exe, 공개 API 없음) — 빌드된 소비자 어셈블리를 리플렉션해 `IMessageSerializable<>` 구현 타입 전수에 `<type fullname="…" preserve="all" />` 를 생성. 생성 코드와 손으로 쓴 메시지를 구분하지 않는다(등록 경로 동일). `--out` 은 파일 이름이 `link.xml` 이 아니면 exit 2 로 거부한다 |
| 이름 규약 | IL 규약 — 중첩 타입 `+` → `/`, 제네릭 **정의**는 arity 접미사(`` `1 ``) 유지. 닫힌 구성(`Envelope<Ping>`)은 넣지 않는다(모듈 초기화자의 `RegisterGenericConstruction<Envelope<Ping>>()` 정적 호출로 이미 보존) |
| 자동 주입 없음 | MSBuild 타깃으로 소비자 빌드에 끼워 넣지 않는다 — Unity 는 MSBuild 를 돌리지 않고, .NET 소비자 빌드에 파일 쓰기 부작용을 만들지 않는다. 생성은 명시적 1회 명령(`--out`) |
| UPM 배치 | `Packages/com.ds.messageprotocol/` 에 `package.json` + `Runtime/*.dll` 을 두는 절차를 가이드에 문서화. **패키지 폴더 안에는 `link.xml` 을 넣지 않는다** — Unity 는 `Packages/` 내부 링커 디스크립터를 읽지 않는다. 소비자가 nupkg 의 `unity~/link.xml` 또는 안내된 한 줄을 `Assets/<폴더>/link.xml` 로 복사한다. 분석기 DLL `.meta` 에 `RoslynAnalyzer` 라벨이 필요하다 |
| 버전 | **3.6.1 (patch)** — 공개 API·와이어·생성 코드 바이트 불변, 패키지 내용물·문서·도구만 추가(선례 3.2.1) |

검증: `Test/MessageProtocol.Tests/UnityLinkManifestTests.cs` + `UnityLinkManifestVerifierTests.cs` 24건(net8.0 실측) — 배포 link.xml 스키마·Core 전체 보존, 생성 매니페스트의 전수 포함(실측 Tests 69 + NetStandardFixtures 5 = **74타입/2어셈블리**), 다중 어셈블리, 타입 엔트리 누락 탐지, 스키마 거부(루트 레벨 `<type>`·fullname·preserve·미지원 요소·비정형 XML), IL 이름 규약(`` `1 ``·`/`), 자식 없는 `<assembly>` = 전체 보존. 검증기는 추가로 **`preserve="nothing"`/`fields`/`methods` 미루팅**, **컨테이너 어셈블리명 불일치**, **타입을 다른 컨테이너로 이동**, **Core 어셈블리명 변경·엔트리 누락**, **필수 타입 누락**을 실패로 판정한다. 5종 변조 fixture(`--verify-mutations`)가 각 조건을 실제로 거부하는지 확인하고 mutant XML 을 남긴다. 소비자 의존성 누락(`ReflectionTypeLoadException`)은 `Assembly-CSharp.dll`+`UnityEngine.CoreModule` 픽스처로 **exit 3(검증 불가)** 에 고정했다. 스크립트 `scripts/check-unity-linkxml`(+`.cmd`)이 ① 배포 파일 스키마 ② 매니페스트 생성(`Assets/MessageProtocol.Consumer/link.xml`) ③ `--check` 전수 포함 ④ 변조 5종 거부 ⑤ 양쪽 nupkg 의 `unity~/link.xml` 실물 검사를 실행한다. **한계: 실제 IL2CPP 스트리핑 빌드는 이 저장소 CI 범위 밖** — Unity 배치모드가 없어 UniNet 샌드박스에서 수동 검증한다(가이드 6절 표).

## F20. 압축 — 전송 계층 제공, MP 미구현 (MP-F06 · 정책 종결)

**구현하지 않는다.** 파이프라인 계층 압축은 DS_Communication 이 이미 제공하므로(3.1.0 `CompressionEnabled`), MP 레벨 압축은 같은 일을 두 계층에서 하는 중복이다(하향 구현 원칙 — 아래 계층이 이미 하면 위 계층은 만들지 않는다). 범위 밖 판정 자체는 같은 문서 「범위 밖 (Legacy와 동일)」 절의 "압축" 항목과 일치하며, 이 항목은 그 판정의 **근거와 링크를 고정**한다.

| 항목 | 사실 |
| ----- | ---- |
| 제공 위치 | DS_Communication **파이프라인**(전송 계층 아님) — `MessageQueueOptions.CompressionEnabled`(기본 false), BrotliStream Fastest, `CompressionThresholdBytes` 기본 512, `MaxDecompressedFrameBytes` 기본 4MB, 와이어 길이 접두사 상위 비트 플래그, 카운터 |
| MP 에서 하지 않는 것 | 프레임 압축 플래그 비트·압축 payload·압축 해제 진입점을 **추가하지 않는다**. 헤더 여유 비트는 다른 용도로 남긴다(`Source/Shared/MessageFlag.cs`) |
| 문서 링크 | DS_Communication README §Payload compression (3.1.0, opt-in) · `Document/03-Reference/Configuration.md` · `Document/02-Architecture/Pipeline.md` · 그쪽 ADR 0016 |
| 재검토 | 전송 계층을 쓰지 않는 소비자가 프레임 단위 압축을 요구하거나 DS_Communication 이 압축을 포기하면, 그때 새 ADR 로 결정한다(지금 구현하지 않은 것을 미리 만들지 않는다) |

검증: 코드 변경 0 — 본 항목은 정책 기록이다. 근거 확인은 DS_Communication 문서·소스 대조로 했고, 이 저장소의 게이트(빌드·테스트)는 F19 의 변경만 대상으로 한다.

## 관련

- [[ADR-0001-Rewrite-Bootstrap]] — 구현 전 확정 결정 (네임스페이스·테스트·순서·버전)
- [CONTEXT](../00-AI/CONTEXT.md)
- Legacy 문서: `Legacy/Document/01-Overview/Scope.md`, `Legacy/Document/03-Reference/Public-API.md`
