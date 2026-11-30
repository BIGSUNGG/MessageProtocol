---
project: DS_MessageProtocol
type: reference
status: stable
tags: [api]
updated: 2026-11-29
---

# Public API

공개 타입·진입점 레퍼런스. 구현 세부보다 계약 표면을 적는다. (모든 공개 타입 네임스페이스: `MessageProtocol` 또는 `MessageProtocol.Serialize`.)

## 진입점

| API | 설명 |
| ----- | ------ |
| `MessageSerializer` | 등록·Serialize·Deserialize 정적 진입점 (`MessageProtocol.Serialize`) |
| `MessageBufferWriter` / `MessageBufferReader` | 페이로드 버퍼 I/O (리틀엔디안, forward-only) |
| `PooledBuffer` | 풀링된 직렬화 결과 (Dispose 멱등). struct 사본 전체가 참조형 소유 홀더를 공유해 **어떤 사본이 Dispose 해도 풀 반납은 정확히 한 번**이고 나머지 사본의 뷰는 비어 있다(KI-37, 2.3.1). `Empty`·`Memory`·`UnsafeArraySegment` 는 2.3.0 부터 [Obsolete(error:false)] — 이 저장소·테스트·Sandbox·DS_RPC 전체에서 무참조(2026-09-08 감사)로 다음 major 제거 후보다 |
| `MessageWireFormat` | 헤더 크기·상수·MessageId 조립/분해 헬퍼 |
| `MessageFlag` | 헤더 flags 니블 (`NonIdMessage` / `Standalone` / `Parent` / `Child`) |

`MessageWireFormat` 상수: `NonIdHeaderSize=1`, `IdHeaderSize=4`, `GenericIdHeaderSize=7`(제네릭 헤더 = 헤더 1바이트 + MessageId 3바이트 + 구성 ClassId 3바이트), `NullSizedPayloadLength=-1`, `DefaultStreamCapacity=256`, `NibbleMask=0x0F`, `MessageIdValueMask=0x00FFFFFF`. `MessageFlag` 니블은 `NonIdMessage`/`Standalone`/`Parent`/`Child` 외에 **`Generic`(플래그 니블 0 예약)** — 제네릭 와이어 메시지는 전용 플래그로 조립되고 `IsGenericMessage(header)` 로 판별한다. 역방향 해독(`TryReadKind`·`TryReadCategory`·`TryReadMessageId`·`TryReadClassId`·`TryReadHeader`)은 예외 없이 `bool` 을 돌려주며 [프레임 판독·덤프](#프레임-판독덤프-messageframe) 와 디스패치 라우팅이 공유한다.

버퍼 I/O 계약: 위치는 forward-only — `Skip`·`Advance` 는 음수 `count` 를 `ArgumentOutOfRangeException` 으로 거부하고(되돌려 이미 소비·기록한 구간을 다시 읽거나 덮어쓰는 것 차단), 범위를 넘는 전진은 reader `EndOfStreamException` / writer `InvalidOperationException` 을 던진다. 문자열 길이 접두사는 `-1` 만 null 이고 그 외 음수는 `InvalidDataException` 으로 거부된다. 버퍼는 단일 `byte[]` 이라 페이로드 상한은 배열 상한(`0X7FEFFFFF` 바이트)이며, 이를 넘는 문자열은 `WriteString` 이 `ArgumentException` 으로 거부한다(용량 산술은 `long` — int 오버플로로 증설이 건너뛰어지지 않음). `WriteString` 은 전부 ASCII 인 문자열에서 `4 + charCount` 만 예약하고(비ASCII·서로게이트가 있으면 종전 최악 상한 `4 + 3×charCount + 3`), 예약 크기만 달라질 뿐 와이어 바이트는 동일하다(audit MP-PERF-002 · 3.6.3). writer 증설도 `long` 산술 + 상한 clamp 라 1GB 너머에서도 **배증 여지를 유지**한다(정확 요구량 대여로 퇴보해 성장 비용이 제곱이 되지 않음 — Known-Issues KI-7), 상한을 넘는 용량 요구는 할당을 시도하지 않고 `InvalidOperationException` 으로 거부한다. `PatchInt32(offset, value)` 는 **기록된 구간**(`0 .. Length-4`) 안에서만 동작하고 밖이면 `ArgumentOutOfRangeException` — 대여 배열의 미기록 바이트(나중에 풀로 돌아감)에 쓰지 못한다.

중첩 깊이 계약: `MessageBufferReader` 는 중첩 객체 역직렬화 깊이를 reader 단위로 센다 — `EnterNestedObject()` 는 상한(`MaxNestingDepth`, 기본 `MessageBufferReader.DefaultMaxNestingDepth = 64`)에 도달하면 `InvalidDataException` 을 던지고(와이어 내용 불법 — 경계 `EndOfStreamException` 과 구분), `LeaveNestedObject()` 는 깊이를 1 낮춘다(0 아래로 클램프 — 짝이 맞지 않는 호출이 가드를 무력화하지 못함). 현재 깊이는 `NestingDepth` 로 관찰한다. 생성 코드(그래프 내부 중첩 객체·그래프 밖 메시지 위임)와 `MessageSerializer.DeserializeFromReader`(타입 매개변수 멤버·외부 호출자)가 재귀 지점에서 이 쌍을 호출하므로, 불신 피어가 작은 프레임에 `ReferenceKind.NewObject` 만 늘어놓아 재귀 스택을 소진시키는 것(스택 오버플로 — catch 불가, 프로세스 사망)이 차단된다. **수동 구현도 중첩 객체를 재귀로 판독할 때 같은 쌍을 호출해야 한다.** 합법적으로 깊은 객체 그래프는 `new MessageBufferReader(buffer, maxNestingDepth)` 로 상한을 올려 처리하며(0 이하 `ArgumentOutOfRangeException`), 상한은 스레드 스택 크기보다 작아야 한다.

쓰기 쪽도 동일한 계약을 갖는다 — `MessageBufferWriter.EnterNestedObject()` 는 상한(`MaxNestingDepth`, 기본 `MessageBufferWriter.DefaultMaxNestingDepth` = reader 기본값과 **동일하게 고정**) 도달 시 `InvalidOperationException` 을 던지고(와이어 손상이 아니라 호출자 객체 그래프가 너무 깊은 경우라 예외 타입이 다르다), `LeaveNestedObject()` 는 0 아래로 클램프하며 낮춘다. 생성 코드(그래프 내부 중첩 객체·그래프 밖 메시지 위임)와 `MessageSerializer.SerializeToWriter`(타입 매개변수·추상 메시지 멤버, 수동 구현)가 재귀 지점에서 이 쌍을 호출하므로, 수만 노드 연결 리스트·깊은 트리나 **디스패치 멤버로 돌아가는 순환 그래프**(그 경로는 백레퍼런스를 추적하지 않음)가 쓰기 재귀로 스택을 소진시키는 것(catch 불가 스택 오버플로)이 차단된다. 상한은 `MessageBufferWriter.Create(initialCapacity, maxNestingDepth)` 로 올리며(0 이하 `ArgumentOutOfRangeException`), **깊은 그래프를 보내려면 수신 측 reader 상한도 같이 올려야 한다**(기본값이 서로 같으므로 기본 설정끼리는 쓴 것은 항상 읽힌다).

## 메시지 타입 속성

| 속성 | 역할 |
| ------ | ------ |
| `MessageAttribute(MessageKind kind = Automatic, uint id = 0, MessageCategory category = Category0)` | 메시지 선언의 **유일한** 속성 — 종류·ID·카테고리를 모두 생성자 인자로 받는다. `kind`: `Automatic`(계층 자동 추론 — 조상 메시지 → Child, 동일 컴파일 `[Message]` 파생 → Parent, 나머지 → Standalone) · `Standalone` · `Parent`(계층 꼭대기) · `Child`(부모 필수, 수동 id ≠ 0) · `NonId`(헤더 1바이트, id·category 인자 금지 → `MSGPROT018`). `id` 생략(0)이면 FullName FNV-1a 해시 24비트, 명시하면 수동 할당(Automatic+수동 id 도 가능, 수동 0 은 표현 불가). 해시 충돌·Child 해시 0 은 `MSGPROT016`/`MSGPROT017` 로 거부. 제네릭 선언부에 쓰면 선언 MessageId 만 id 값으로 대체(구성은 `[GenericMessage]` 그대로) |
| `MessageKind` | `Automatic`/`Standalone`/`Parent`/`Child`/`NonId` 공개 열거 (`MessageProtocol` 네임스페이스, `Source/Shared` 단일 소스) |
| `GenericMessageAttribute(typeof(닫힌 구성), ClassId)` | 제네릭 구성 선언 (`AllowMultiple`) — 선언부·캐리어 아무 타입에나 구성마다 부착. `ClassId` 범위 1..2^24-1. 구성 등록은 `[ModuleInitializer]` 의 `RegisterGenericConstruction<T>` 로 발행된다 |

ID 값 범위: `0 .. 2^24-1`. 해시 ID(id 생략)는 `MessageIdHash.FromFullName(fullName)`(런타임 공개 헬퍼 — FNV-1a 32 → 24비트 마스크, `Source/Shared` 단일 소스로 생성기와 동일 알고리즘)로 계산된다. FullName 은 BCL `Type.FullName` 관례(네임스페이스 점 + 중첩 `+` + 제네릭 차수 `` `n ``). category 니블(0..15)은 `category` 생성자 인자로 지정(기본 `Category0`) — 범위 밖 값은 `MSGPROT013`.

## 멤버 속성

| 속성 | 대상 | 역할 |
|------|------|------|
| `MessageIgnoreAttribute` | field/property | 직렬화 제외 |
| `MessageIncludeAttribute` | field/property | 직렬화 포함 (비공개 멤버 포함 시 사용) |
| `VarIntAttribute` | field/property (`int`·`uint`·`long`·`ulong` 만) | 옵트인 가변 길이 인코딩 — 미부여 멤버·미부여 메시지는 바이트 단위로 종전과 동일. 지원 밖 타입에 붙이면 `MSGPROT023` |

우선순위: `MessageIgnore` > `MessageInclude` > public 접근성.

## 정수·컬렉션 인코딩 (3.4.0)

와이어 형식은 기존 바이트를 그대로 두고 옵트인으로만 넓혔다 — [ADR-0011](../05-Decisions/ADR-0011-varint-integer-encoding.md)(varint)·[ADR-0012](../05-Decisions/ADR-0012-collection-member-types.md)(collection/nullable).

### 멤버 타입

| 멤버 | 와이어 |
| ---- | ----- |
| `Dictionary<TKey,TValue>?` | `int32 count`(`-1`=null) + **키 오름차순** (key,value) 쌍 |
| `HashSet<T>?` | `int32 count`(`-1`=null) + **오름차순** 요소 |
| `T?` (값 타입) | `byte tag`(0=null, 1=와이어 있음) + 값 |
| `[VarInt] int`/`uint`/`long`/`ulong` | base-128 가변 길이 (부호 있는 값은 ZigZag 선기록) |

- **순서는 계약이다** — 사입 순서에 의존하지 않으므로 같은 데이터는 같은 바이트가 된다. 비교자는 `string` → `StringComparer.Ordinal`, 그 밖 → `Comparer<T>.Default`. 두 키가 비교자 기준 동률이면 **쓰기 시 `InvalidOperationException`** (조용한 비결정성 차단).
- **키는 정렬 가능해야 한다** — `IComparable<T>`·정렬 가능 프리미티브·enum 이 아니면 `MSGPROT022`. 구체 `Dictionary<,>`·`HashSet<>` 만 지원하고 `IDictionary<,>`·`ISet<>`·`SortedDictionary<,>` 은 종전대로 `MSGPROT006`.
- **읽기 중복** — 중복 키는 마지막 값 승리(`dict[key]=value`), set 중복 요소는 `Add` 로 합침.

### `MessageBufferWriter` 추가 메서드

| API | 설명 |
| ---- | ------ |
| `WriteVarInt(int)` | ZigZag 후 base-128. 1~5바이트 |
| `WriteVarUInt(uint)` | 부호 없는 그대로 base-128. 1~5바이트 |
| `WriteVarLong(long)` | ZigZag 후 base-128. 1~10바이트 |
| `WriteVarULong(ulong)` | 부호 없는 그대로 base-128. 1~10바이트 |

### `MessageBufferReader` 추가 메서드

| API | 설명 |
| ---- | ------ |
| `ReadVarInt()` / `ReadVarUInt()` | 5번째 바이트(index 4)의 값이 `0x0F` 초과(상위 4비트 또는 계속 비트) → `InvalidDataException` |
| `ReadVarLong()` / `ReadVarULong()` | 10번째 바이트(index 9)의 값이 `0x01` 초과(계속 비트 포함) → `InvalidDataException` |
| `ReadCollectionLength()` | `int32` 접두사를 읽어 `-1`(null)·유효 개수를 돌려준다. 음수(≠-1) 또는 `MaxCollectionLength` 초과 → `InvalidDataException`. 생성 코드의 컬렉션 읽기 중 **원소가 1바이트 고정이 아닌** 모든 형태(`Dictionary`·`HashSet`·`string[]`·`int[]`·`List<T>` 등)가 이 메서드를 쓴다 |
| `ReadFrameBoundedCollectionLength()` | 같은 접두사를 읽되 **개수 상한을 적용하지 않는다** — `-1`(null)·음수(≠-1) 거부 정책은 동일하고, 접두사가 남은 바이트보다 크면 **스스로** `EndOfStreamException` 으로 거부한다(3.6.5, MP-SEC-003). 생성 코드의 `byte[]`·`sbyte[]`·`List<byte>`·`List<sbyte>` 읽기가 쓴다. 원소가 1바이트 고정이라 할당이 프레임 잔여 바이트로 제한되므로 상한이 막을 증폭이 없다(3.6.4). `Memory<byte>`/`ReadOnlyMemory<byte>` 멤버는 이 경로를 쓰지 않는다 — 미지원 타입이며 생성 시 `MSGPROT006` 이다 |
| `MessageBufferReader(span, maxNestingDepth, maxCollectionLength)` | 개수 상한을 리더 단위로 조정 (`0` 이하 → `ArgumentOutOfRangeException`) |
| `DefaultMaxCollectionLength` / `MaxCollectionLength` | 기본 상한 `1_000_000` 과 인스턴스 상한 |

개수 상한은 **할당 전에** 검사하며 원소가 1바이트 고정이 아닌 **모든** 컬렉션 형태에 적용된다(위조 접두사로 거대 할당 유도 차단, audit MP-SEC-002 · 3.6.3). 3.6.2 이하에서 `T[]`·`List<T>` 는 이 상한을 소급받지 않았으므로, 상한을 넘는 배열/List 프레임은 3.6.3 에서 `InvalidDataException` 으로 거부된다 — 정당하게 100만 개를 넘는 컬렉션을 쓰는 소비자는 리더 상한을 올린다. **바이트 배열은 예외다**: `byte[]`·`sbyte[]`·`List<byte>`·`List<sbyte>` 는 프레임 잔여 바이트로만 제한되므로 1,000,000개를 넘어도 그대로 왕복한다(3.6.3 이 이들을 상한에 넣어 1MB+ 바이너리 페이로드를 거부한 회귀를 3.6.4 가 되돌렸다 — DS_RPC 파라미터가 전부 `byte[]` 다).

## 계약 인터페이스

| 인터페이스 | 기대 static 멤버 |
|------------|------------------|
| `IMessageSerializable<T>` | `Serialize` / `Deserialize` (writer·reader·byte[]) |
| `IHasIdMessageSerializable<T>` | 위 + `public static uint MessageId` |

생성기가 partial에 구현을 붙이거나, 수동으로 동일 형태를 노출한 뒤 등록한다. 수동 구현 시 헤더는 와이어 순서(헤더 바이트 → ID 3바이트)로 직접 기록해야 한다. 판독 시에도 헤더를 검증해 타입 MessageId 와 비교할 것을 권장한다 — 생성 구현은 2.3.2 부터 이 검증으로 다른 타입 바이트의 조용한 재해석을 거부한다(KI-5).

참조 추적 계약(수동 구현 시 필수): 중첩 객체 그래프의 공유·순환 참조는 `MessageSerializer.SerializeContext`·`DeserializeContext` 와 `ReferenceKind`(Null=0 · NewObject=1 · BackReference=2)로 복원한다. 쓰기는 참조 타입 멤버마다 ① null → `ReferenceKind.Null` 1바이트, ② `TryGetObjectId` 가 id 를 주면 `BackReference` + int32 id, ③ 처음이면 `RegisterObject` 후 `NewObject` + 페이로드 순서로 기록하고, 읽기는 같은 순서로 `RegisterNewObject`·`GetObject` 을 호출해야 한다(**양쪽 등록 순서가 동일해야 id 가 맞는다**). **null 은 컨텍스트에 등록·조회하면 안 된다** — `_firstObject is null` 이 빈 슬롯 sentinel 이라 null 등록 시 슬롯이 차지되지 않아 **id 1 이 중복 발급**되고 백레퍼런스가 다른 인스턴스로 해석된다(예외 없는 객체 그래프 손상 — Known-Issues KI-30). 세 메서드(`RegisterObject`·`TryGetObjectId`·`RegisterNewObject`)는 null 을 `ArgumentNullException` 으로 거부한다. 재귀 지점에서 중첩 깊이 계상(`EnterNestedObject`·`LeaveNestedObject`)도 호출해야 한다(KI-14·KI-25).

## 메시지 계약 카탈로그

등록된 메시지의 ID·타입·레이아웃을 런타임에 조회하는 표면. 별도 등록부는 없다 — 모든 답이 `MessageSerializer` 의 등록 테이블에서 나온다. 카탈로그는 **선언된 계약**(= 지문 상수를 가진 생성 타입, ADR-0010 §6)만 담으므로 그 범위에서는 디스패치와 어긋날 수 없고, 손수 `RegisterType` 타입은 디스패치되지만 카탈로그·드리프트 검사 대상이 아니다. **구성 등록이 있는** 제네릭 메시지는 **open 정의 하나**가 그 계약 행이고(ClassId 0), 닫힌 구성은 같은 MessageId 를 공유하므로 별도 행을 만들지 않는다(구성 선언이 없는 제네릭 선언은 행 없음).

행 키가 MessageId 하나이므로 **서로 다른 두 제네릭 선언이 같은 MessageId 를 쓰면 한 행만 남는다** — 먼저 등록한 정의가 행을 차지하고 그 선택은 모듈 초기화 실행 순서에 의존한다. 행이 아닌 정의는 카탈로그·드리프트 게이트 밖이며, `MessageFrame.FormatDump` 는 그 정의의 프레임도 행이 가리키는 정의의 이름으로 인쇄한다. 생성기는 이 중복을 진단하지 않는다 — 가드로 승격하면 지금 컴파일되는 조합(같은 MessageId·다른 ClassId)이 빌드 실패가 되므로 파괴적 변경이고 별도 ADR 결정이 필요하다.

| API | 반환 | 설명 |
| ----- | ------ | ------ |
| `MessageContract` (`readonly record struct`) | — | `uint MessageId`, `uint ClassId`, `MessageKind Kind`, `MessageCategory Category`, `string TypeName`, `string LayoutFingerprint` |
| `MessageCatalog.Snapshot()` | `IReadOnlyList<MessageContract>` | 선언된 계약 전체, `MessageId` 오름차순 고정 |
| `MessageCatalog.Contains(uint messageId)` | `bool` | 이 MessageId 가 선언된 계약인가(제네릭 메시지는 정의 id 로 참) |
| `MessageCatalog.GetTypeName(uint messageId)` | `string?` | 등록된 CLR 전체 이름, 없으면 `null` |
| `MessageCatalog.GetWireLayout(uint messageId)` | `string?` | 생성 `WireLayout` 상수(멤버별 정수 인코딩: `Name:Type:varint\|fixed;…`)를 리플렉션으로 읽어 돌려준다. 미등록·미생성 타입이면 `null` |
| `MessageCatalog.Verify(IEnumerable<MessageContract> expected)` | `IReadOnlyList<string>` | 기대 스냅샷과의 차이 목록. **예외 없음** — 빈 목록이 일치. `expected` 는 선언 계약의 권위다: 여기 없는 등록은 차이로 보고하고, 같은 MessageId 를 두 번 넣는 것 자체가 오류 줄이다 |

계약의 정의와 지문 규격은 [ADR-0010](../05-Decisions/ADR-0010-Layout-Fingerprint.md) 이다. 지문 외에 사람이 읽는 인코딩 표면이 하나 더 있다 — 모든 생성 타입이 `public const string WireLayout = "Small:int:varint;Fixed:int:fixed";` 를 방출하고 `MessageCatalog.GetWireLayout` 이 그것을 읽는다(루트 페이로드 멤버만, 와이어 순서). `WireLayout`·`LayoutFingerprint` 는 **생성 예약 이름**이라 같은 이름의 사용자 멤버는 `MSGPROT020`(Error) 이고, `WireLayout` 은 3.4.0 에서 새로 방출되므로 3.3.x 에서 컴파일되던 동명 멤버는 마이그레이션에서 리네임해야 한다([ADR-0011](../05-Decisions/ADR-0011-varint-integer-encoding.md)). 지문이 "바뀌었는가" 를 해시로 답한다면 `WireLayout` 은 "정수 멤버가 어떻게 인코딩되는가" 를 말로 답한다.

- **선언된 계약만 담는다**: 생성기가 만든 `[Message]` 타입(=`LayoutFingerprint` 상수를 가진 타입)이 계약이다. `MessageSerializer.RegisterType` 으로 런타임 등록된 손수 구현 타입은 카탈로그에 나타나지 않는다. NonId 타입은 와이어에 MessageId 가 없으므로 제외한다. 구성 등록이 있는 제네릭 메시지는 open 정의가 한 행으로 들어간다 — 닫힌 구성은 같은 MessageId 를 공유하고 ClassId 가 와이어에만 있으므로 행을 더하지 않는다(`MessageContract.ClassId` = 0). 서로 다른 두 제네릭 선언이 같은 MessageId 를 쓰면 한 행만 남으므로 그 조합은 계약을 MessageId 로 식별하지 못한다 — 생성기는 이를 진단하지 않는다.
- **레이아웃 지문**: 생성기가 `public const string LayoutFingerprint = "<16 hex>";` 를 방출한다. 멤버 순서·타입·필드 삭제/추가는 지문을 바꾸고, 주석·메서드·프로퍼티 **이름**만 바뀌는 리팩터링(와이어 동일)은 바꾸지 않는다. **제네릭 선언은 등록되는 구성의 `(ClassId, 구성 타입)` 쌍도 정규 문자열에 넣는다**(`|constructions:1:Ns.Envelope<int>,2:Ns.Envelope<string>`, 선언부·**같은 컴파일 단위의** 별도 캐리어에 붙은 속성 전체) — ClassId 는 페이로드 바이트가 아니지만 `(MessageId, ClassId)` 라우팅 키의 절반이라 재번호뿐 아니라 **두 구성의 ClassId 맞교환(재배선)** 도 지문을 바꾼다. **다른 어셈블리에 붙은 캐리어는 그 어셈블리의 컴파일에서만 보이므로 선언 어셈블리의 지문에 들어가지 않는다** — 크로스 어셈블리 재번호는 지문 게이트가 잡지 못하고 런타임 `GetGenericClassId` 맵 대조가 필요하다. 정확한 정규 문자열은 ADR-0010 참조.
- **`Verify` 메시지 형식** — MessageId 와 필드 이름이 항상 들어 있다.
  `MessageId 0x20000068 LayoutFingerprint expected '780219066828d2a4' but was 'ab0a98f1165b5669'.` /
  `MessageId 0x… (타입 이름) is in the expected snapshot but is not registered in this process.` /
  `MessageId 0x… (타입 이름) is registered in this process but is missing from the expected snapshot.` /
  `MessageId 0x… appears more than once in the expected snapshot; …`
- **드리프트 게이트**: `Test/MessageProtocol.Tests/Contracts/message-catalog.json` 골든 스냅샷과 `Snapshot()` 이 정확히 일치해야 테스트가 통과한다. 갱신은 `scripts/update-contract-snapshot --update`(또는 Windows `scripts\update-contract-snapshot.cmd --update`)로만 하고, 그 diff 를 리뷰에서 검토한다. 스냅샷 직렬화 형식은 `Test/MessageProtocol.ContractSnapshot/ContractSnapshotFile.cs` 하나에 있다(버전·배열 최상위, LF, 2칸 들여쓰기).
- `Snapshot()`·`GetTypeName()` 은 지문 상수를 리플렉션으로 읽는다 — 제어 루프가 아니라 시작 시점·진단 시점에 호출하는 API 다.

## 다중 프로토콜 스코프 (MP-F10 · 3.5.0)

한 프로세스에서 서로 다른 프로토콜(모듈)이 각자의 MessageId 공간을 쓰는 표면. 기본 스코프는 종전 동작과 100% 동일하고, `MessageSerializer` 의 모든 static API 는 `ProtocolScope.Default` 로 위임한다(구현 1개).

| API | 설명 |
| ----- | ------ |
| `ProtocolScope.Default` | 기본 스코프(`"default"`). `ProtocolScope.For("default")` 는 **같은 인스턴스**를 돌려준다 |
| `ProtocolScope.For(string)` / `For(MessageProtocolId)` | 이름으로 스코프 조회(없으면 생성 후 등록). null 은 `ArgumentNullException`, 빈/공백은 `ArgumentException` |
| `MessageProtocolId` | 값 동등성(class) 식별자 + `MessageProtocolId.Default`. struct 가 아닌 이유는 `default(MessageProtocolId)` 가 어떤 스코프와도 같지 않은 값을 만들기 때문이다 |
| `scope.ProtocolId` | 그 스코프의 id |
| `scope.RegisterHasIdMessage<T>(…)` / `RegisterNonIdMessage<T>(…)` / `RegisterGenericConstruction<T>(…)` / `RegisterType(Type)` | `MessageSerializer` 대응 메서드와 같은 등록을 **이 스코프에** 발행 |
| `scope.Serialize(object)` / `SerializePooled(object)` / `SerializeToWriter(object, ref …)` | 이 스코프의 writer 표로 object 디스패치 |
| `scope.Deserialize(byte[]\|Span\|Memory)` / `DeserializeExact(…)` / `DeserializeFromReader(ref …)` | 이 스코프의 reader 표로 라우팅 |
| `scope.Contains(uint)` / `TryGetRegisteredType(uint, out Type)` / `RegisteredMessageIdCount` | 이 스코프의 등록 상태 |
| `ProtocolScopeMismatchException` | `DiagnosticCode`(`MSGPROT101`/`MSGPROT102`) + 메시지. **`KeyNotFoundException` 파생**이라 기존 `catch (KeyNotFoundException)` 계약이 그대로 동작한다 |
| `MessageCatalog.Snapshot(scope)` / `Verify(expected, scope)` / `ProtocolIds()` | 스코프별 카탈로그·검증, 선언 계약을 가진 스코프 id 목록(정렬). 무인자 `Snapshot()`/`Verify()` 는 기본 스코프이며 `MessageContract` 6필드·골든 직렬화 형식은 불변 |

- **소유권** — 한 CLR 타입은 정확히 한 스코프에 속한다. 다른 스코프가 같은 타입을 등록하면 `ProtocolScopeMismatchException`(`MSGPROT101`)이고 아무 것도 발행되지 않는다(타입 표·writer/reader 표·id 표·소유 맵 모두 되돌림). 같은 스코프 경쟁에서 진 쪽은 클레임을 해제하지 않는다 — KI-38 claim-first 규약 유지.
- **교차 스코프 프레임** — 디스패치 키가 없고 같은 wire id 를 가진 **유일한** 다른 스코프가 있으면 `MSGPROT102` 로 거부하고 메시지에 두 프로토콜 이름과 "프레임에는 프로토콜 태그가 없다"는 사실을 적는다. 어느 스코프로 읽을지는 수신 측이 정한다.
- **자동 등록 예외** — 기본 스코프의 object 경로만 종전 지연 복구(`RegisterType` 재시도)를 유지한다. 이름 있는 스코프의 미등록 타입은 `MSGPROT101`(다른 스코프 소유) 또는 안내 `InvalidOperationException` 이다 — 등록을 임의의 스코프로 옮기지 않는다. 안내의 등록 호출은 **그 스코프를 지목**한다(`ProtocolScope.For("billing").RegisterType(typeof(X))`); 기본 스코프 안내 문구는 종전 그대로다.
- **생성기** — `[assembly: MessageProtocolScope("billing")]` 가 있으면 그 어셈블리의 등록 호출이 `ProtocolScope.For("billing").Register…` 로 **호출 지점에 인라인**된다. 모듈 이니셜라이저 간 순서는 CLR 이 보장하지 않으므로, 스코프를 만드는 별도 이니셜라이저에 기대면 등록이 조용히 기본 스코프로 갈 수 있다(`EmitState.ProtocolScopeId` 주석·ADR-0013). **제네릭 구성의 ClassId 조회도 같은 스코프를 쓴다** — `Serialize` 의 쓰기 ClassId 와 `Deserialize` 의 KI-5 기대 ClassId 가 `state.ProtocolScopeId` 로 `ProtocolScope.For(…)` 를 지목하고, 미등록 구성 안내문도 그 스코프의 `RegisterGenericConstruction` 을 지목한다(기본 스코프 방출문은 종전과 바이트 단위로 동일). 어트리뷰트가 없으면 방출문은 종전과 **바이트 단위로 동일**하다. `RegisterPopulate` 는 타입 고유 캐시라 스코프를 갖지 않는다.
- **지문** — 레이아웃 지문·`WireLayout` 은 스코프와 무관하게 같다(스코프는 와이어에 없으므로 지문도 스코프를 반영하지 않는다).

## 인스턴스 재사용 (DeserializeInto)

수신 측 오브젝트 풀 재사용. 송신의 `SerializePooled` 반대편이며, 와이어 포맷·프레임 레이아웃은 그대로다(ADR-0006 동결 유지).

| API | 설명 |
| ----- | ------ |
| `reader.DeserializeInto<T>(target)` | `MessageBufferReader` 확장. 리더의 남은 바이트를 프레임으로 보고 `target` 을 **완전 덮어쓰기**로 채운다. 리더는 값 전달이라 호출자의 위치가 움직이지 않는다 |
| `MessageSerializer.TryDeserializeInto<T>(ref reader, target, out string? error)` | 비예외 변형. **프레임 거부**는 `false` + 사람이 읽는 사유이고 성공 시에만 `reader` 를 진행시킨다 — 짧은 id/제네릭 헤더·빈 중첩 프레임 같은 프레임 절단은 중첩 런타임 디스패치를 거쳐도 `InvalidDataException` 으로 분류되어 `false` 로 남는다(MP-ARCH-014). **구성 오류**는 `false` 가 아니라 예외다 — `target` 이 null 이면 `ArgumentNullException`, populate 델리게이트가 없는 타입이면 `InvalidOperationException`, 등록된 populate 델리게이트 **자체가 `ArgumentException` 을 던지면** `InvalidOperationException`(`populate delegate for '<타입>' failed: <원문>` + 원예외 `InnerException`) |
| `MessageSerializer.RegisterPopulate<T>(TypedPopulateRefAction<T>)` | `__PopulatePayload_` 계층에 대응하는 populate 델리게이트 등록(`TypedPopulateRefAction<T>(ref MessageBufferReader, T)`). 생성기가 모듈 이니셜라이저에서 자동 호출하고, 손수 구현 타입은 직접 호출한다. **다른 등록 API 와 순서 무관** — 델리게이트 등록(`RegisterHasIdMessage`·`RegisterNonIdMessage`)이 나중에 와도 이미 등록한 populate 를 덮어쓰지 않는다. **같은 타입에 다른 델리게이트를 두 번 등록하면 `InvalidOperationException`**(같은 델리게이트 재등록은 멱등) |

의미론 (테스트로 고정):

- **완전 덮어쓰기** — 와이어가 `null` 로 표시한 참조형 멤버는 `null` 이 된다. 와이어에 실린 멤버는 이전 값이 어떤 형태로도 남지 않는다. 반대로 **와이어에 없는 멤버는 이전 값이 그대로 유지된다** — `[MessageIgnore]` 멤버와 와이어에 실리지 않는 프로퍼티는 재사용 경로가 건드리지 않는다.
- **컬렉션** — 이미 `List<T>` 인스턴스를 들고 있으면 그 인스턴스를 `Clear()` 후 다시 채운다(인스턴스 동일성 유지, 재할당 없음). 배열은 교체한다(리사이즈 불가). 다른 `IList<T>` 구현을 들고 있으면 `List<T>` 를 새로 만든다.
- **중첩 객체는 항상 새 인스턴스** — 와이어에 객체 정체성이 없어 재사용이 불가능하다. 재사용 이득은 루트(와 컬렉션)에 한정된다.
- **가드는 한 벌만** — 헤더 검증(타입 불일치·제네릭 ClassId)은 생성 코드의 `__ReadPayloadHeader_*` 한 곳에 있고 `Deserialize` 와 재사용 경로가 **같은 메서드**를 호출한다. NonId 잔여 바이트 검사(KI-5)도 타입 진입점과 같은 규칙·같은 예외 문구를 쓴다.
- **거부는 롤백이 아니다** — 헤더가 거부되면 `target` 은 손대지 않은 상태다. 헤더가 통과한 뒤 페이로드 중간에서 실패하면 이미 읽은 멤버는 반영된 채로 남는다(되돌리려면 그래프 사본이 필요하다). 실패한 리더 위치는 진행되지 않으므로 같은 바이트를 보고·재시도할 수 있다. 실패 후 인스턴스를 계속 쓰려면 다시 채우거나 버려야 한다.

지원 범위: 재사용은 **생성기 등록 타입**(비제네릭 메시지)과 populate 델리게이트를 직접 등록한 손수 타입에 한한다. 닫힌 제네릭 구성은 모듈 이니셜라이저를 방출하지 않아 populate 델리게이트가 없으므로 `DeserializeInto` 가 타입 이름을 담은 `InvalidOperationException` 을 던진다(제네릭 메시지도 `Deserialize<T>` 는 종전대로 동작). 값 타입 루트는 재사용 대상이 아니다.

## 프레임 판독·덤프 (`MessageFrame`)

프레임을 **역직렬화하지 않고** 무슨 메시지인지, 프레임 구조가 성립하는지, 로그에 무엇을 찍을지 답하는 진단 표면. 잘못된 입력에도 예외를 던지지 않는다 — 진단 도구가 설명해야 하는 프레임에서 먼저 죽으면 안 된다.

| API | 반환 | 설명 |
| ----- | ------ | ------ |
| `FrameHeader` (`readonly record struct`) | — | `uint? MessageId`, `uint ClassId`, `MessageKind Kind`, `MessageCategory Category`, `int PayloadOffset`, `int PayloadLength`. `PayloadOffset` 이 프레임 종류를 말해준다: `1`=NonId(`MessageId` null, `ClassId` 0), `4`=ID 메시지, `7`=제네릭(`ClassId` 유효) |
| `MessageFrame.TryPeek(ReadOnlySpan<byte>, out FrameHeader, out string? error)` | `bool` | 헤더 해독. 빈 프레임·정의되지 않은 flag 니블·헤더 바이트 부족이면 `false` + 사유 |
| `MessageFrame.TryValidate(ReadOnlySpan<byte>, out string? error)` | `bool` | 프레임 **구조** 검증 — `TryPeek` 과 같은 헤더 규칙(헤더 존재·정의된 종류·종류별 헤더 바이트 완비)을 헤더 출력 없이 적용한다. payload 길이는 별도 불변식이 아니다 — 프레임이 담은 만큼이 길이이고, payload 규칙은 대상 타입이 있어야 판정한다 |
| `MessageFrame.FormatDump(ReadOnlySpan<byte>)` | `string` | 헤더 요약 + `MessageCatalog` 로 해석한 타입 이름(등록됐지만 선언 계약이 아니면 `(not a declared contract)`, 미등록이면 숫자만) + payload hex 32바이트 미리보기 |
| `MessageWireFormat.TryReadKind/TryReadCategory/TryReadMessageId/TryReadClassId` | `bool` | 헤더 바이트만으로 종류·카테고리·MessageId·구성 ClassId 를 읽는 역함수. 모두 무예외 |
| `MessageWireFormat.TryReadHeader(...)` | `bool` | 위 넷 + `headerSize`·`isGeneric`·실패 사유를 한 번에. `MessageFrame` 과 디스패치 라우팅이 **같은 해독기**를 쓴다 |

덤프 출력(2줄 고정):

```
frame 8 byte(s) | kind Standalone | category 0 (0x0) | messageId 0x20000064 (MessageProtocol.Tests.Fixtures.FlatMessage) | payload 4 byte(s) at 4
hex 2A 00 00 00
```

- 카테고리는 숫자로 찍는다 — `MessageCategory` 에 `CategoryMask`(0x0F) 별칭이 있어 `ToString()` 이 값에 따라 `Category15` 대신 `CategoryMask` 를 낼 수 있다.
- 미등록 MessageId 는 `(unregistered)`, 등록됐지만 선언된 계약이 아닌 MessageId(손수 `RegisterType` 타입·제네릭 구성)는 타입 이름 뒤에 `(not a declared contract)` 가 붙는다. NonId 는 `messageId none (NonId frame)`, 제네릭은 `| classId <n>` 세그먼트가 붙는다.
- **hex 미리보기는 payload 원문이다** — 덤프를 외부 로그·이슈·티켓에 붙이기 전에 민감 값이 찍히는지 확인하라.
- payload 가 32바이트를 넘으면 미리보기 뒤에 `… (+N byte(s))` 가 붙고, payload 가 없으면 `hex (no payload)`.
- 깨진 입력은 한 줄이다: `frame 0 byte(s) | unreadable: Frame is empty; a message frame needs at least a header byte.`

**경계** — `TryValidate` 는 "이 바이트가 프레임인가"만 답한다. 타입 대조(KI-5: 다른 타입의 프레임, NonId 잔여 바이트)와 payload 규칙(KI-36 참조 태그, 엄격 UTF-8, 길이 접두사)은 **대상 타입이 있어야** 판정할 수 있으므로 `Deserialize` 계열에 그대로 남는다. 그 규칙들의 디코딩 부품(헤더·id·classId·경계 판정 `HasEmbeddedMessageId`)은 `MessageWireFormat` 한 곳에 있고 진단·디스패치·생성기가 모두 그 부품을 쓴다.

## MessageSerializer

| 메서드 | 설명 |
| -------- | ------ |
| `RegisterHasIdMessage<T>()` / 델리게이트 오버로드 | ID 메시지 등록 |
| `RegisterNonIdMessage<T>()` / 델리게이트 오버로드 | NonId 등록 |
| `RegisterType(Type)` | 리플렉션 기반 등록 |
| `RegisterAssembly(Assembly)` | 그 어셈블리의 생성된 `[ModuleInitializer]` 를 **즉시** 실행해 등록을 발행한다(`RuntimeHelpers.RunModuleConstructor`). 모듈 이니셜라이저는 어셈블리 로드 시점이 아니라 그 어셈블리의 첫 메서드 실행/첫 정적 필드 접근 직전에 지연 실행되므로, `typeof` 로만 핸들러 표를 만드는 **수신 전용 프로세스**는 첫 프레임에서 `KeyNotFoundException`(미등록)을 맞는다 — 시작 시 한 번 호출해 그 경로를 없앤다. 멱등(모듈 이니셜라이저는 최대 1회 실행)이라 이미 실행된 어셈블리에 호출해도 안전하고, 이니셜라이저가 던진 예외(교차 어셈블리 id 충돌 등)는 CLR 이 `TypeInitializationException` 으로 감싸므로 **`InnerException` 에서 원인을 확인**해야 한다(KI-54). netstandard2.1·net6.0 모두 제공(`RuntimeHelpers.RunModuleConstructor(ModuleHandle)` 가 netstandard2.1 API 집합에 포함) |
| `RegisterGenericConstruction<T>(uint classId)` | 닫힌 제네릭 구성 등록 — (MessageId, ClassId) 런타임 키로 reader 디스패치에 올리고 `GetGenericClassId` 를 발행. 생성기가 구성 캐리어의 `[ModuleInitializer]` 에서 호출하지만 수동 시작 등록도 공개 경로다 |
| `GetGenericClassId<T>()` | 닫힌 제네릭 구성의 ClassId 조회(미등록 0). 생성된 제네릭 `Serialize` 가 헤더 뒤 3바이트를 채우기 위해, 생성된 제네릭 `Deserialize` 가 **판독한 3바이트를 그 구성의 등록 ClassId 와 대조**하기 위해 호출한다(등록된 값 && 불일치 → `InvalidDataException`; 미등록 0 은 이전 동작 유지 — KI-5 의 제네릭 사각지대). **스코프 어셈블리의 생성 코드는 `ProtocolScope.For("billing").GetGenericClassId<T>()` 로 그 스코프의 등록을 읽는다**(기본 스코프는 종전과 동일한 `MessageSerializer.GetGenericClassId<T>()`) — 기본 스코프를 읽으면 스코프에 등록된 구성인데도 ClassId 0 이 되어 쓰기는 실패하고 읽기 대조는 휴면한다 |
| `Serialize<T>(T)` / `Serialize<T>(T, ref writer)` | 선언 타입 `T`의 제네릭 캐시 경로 — 런타임 타입 미참조 |
| `Serialize<T>(T, IBufferWriter<byte>)` / `Serialize(object, IBufferWriter<byte>)` | **원자적** sink 쓰기 — 완성 프레임을 한 번에 기록(실패 시 sink 무변경) — [스트리밍·시퀀스 입출력](#스트리밍시퀀스-입출력-mp-f03--360) |
| `Deserialize<T>(ReadOnlySequence<byte>)` / `TryDeserialize<T>(…)` | 세그먼트 시퀀스·부분 읽기(`NeedMoreData`) — [스트리밍·시퀀스 입출력](#스트리밍시퀀스-입출력-mp-f03--360) |
| `Serialize(object)` / `SerializeToWriter` | 런타임 타입 dispatch — 다형성(베이스 변수 + 파생 인스턴스) |
| `SerializePooled<T>` / `SerializePooled(object)` | ArrayPool 기반 결과 (`PooledBuffer`) |
| `Deserialize<T>(...)` | 제네릭 역직렬화 (byte[]/Span/Memory/reader) |
| `Deserialize(byte[]\|Span\|Memory)` | MessageId 기반 object 역직렬화 (Standalone/Group만) |
| `Deserialize(byte[])`·`Deserialize(ReadOnlySpan<byte>)` (object dispatch) | NonId 플래그 프레임 거부는 `InvalidDataException`(2026-09-08, KI-41 — 이전 `InvalidCastException` 폐지). 디스패치 판독의 신규 객체 분기도 타입 불일치 시 안내 `InvalidDataException` |
| `DeserializeFromReader(ref MessageBufferReader)` | reader 현재 위치의 헤더로 등록 타입에 라우팅하는 중첩 object 디스패치 — 타입 매개변수·추상 메시지 멤버 판독과 수동 구현 재귀의 진입점. 중첩 깊이 한 수준을 계상한다(KI-14). 남은 데이터가 없거나 id/제네릭 헤더가 짧으면 **와이어 결함**으로 `InvalidDataException` 을 던진다(허용되지 않은 flags 도 동일) |
| `DeserializeExact<T>(ReadOnlySpan<byte>)`·`DeserializeExact(ReadOnlySpan<byte>)` | 전체 소비 검사 역직렬화(옵션) — 프레임 전체를 정확히 소비해야 성공하고, 남은 바이트가 있으면 와이어 내용 불법으로 `InvalidDataException`(빈 입력은 진입 검증 실패로 `ArgumentException` — 와이어 불법과 진입 오류의 분류 계약). **4바이트 id·7바이트 제네릭 헤더보다 짧은 입력도 와이어 결함이므로 `InvalidDataException`** 이다(빈 입력만 `ArgumentException`). 피어가 다른 멤버 레이아웃으로 쓴 프레임(ADR-0006 레이아웃 동결 위반 — 예: 필드 제거)을 조용한 데이터 유실 대신 크게 실패시킨다(2026-09-09, [Commercial-Readiness-Review](../04-Improvements/Commercial-Readiness-Review.md) 권고 조치 2). 기본 `Deserialize` 는 전송 계층 프레이밍 여유로 뒤에 붙은 바이트를 계속 허용한다. **생성 코드의 `T.Deserialize(byte[])` 도 같은 진입 분류를 따른다** — 빈 배열은 `ArgumentException`("Message data is empty."), null 은 `ArgumentNullException` 이며, 손상 프레임의 `EndOfStreamException`·`InvalidDataException`(짧은 헤더 포함) 과 타입으로 구분된다(KI-56). |

핫 경로 권장: `Serialize(T, ref MessageBufferWriter)` / `SerializePooled<T>` / `Deserialize<T>(Span)`.

미등록 디스패치 계약: object 디스패치(그리고 그 중첩 진입 `DeserializeFromReader`)에서 라우팅 키가 없으면 예외 타입은 종전대로 `KeyNotFoundException` 이지만, 메시지는 16진 와이어 id(헤더 바이트·flags·category 분해, 제네릭이면 MessageId·ClassId)와 **회복 경로**를 적는다 — "프로토콜 어셈블리의 모듈 이니셜라이저가 아직 실행되지 않았을 수 있다" + `MessageSerializer.RegisterAssembly(assembly)` 호출(또는 타입을 한 번 사용) 안내. 이 테이블은 생성된 `[ModuleInitializer]` 또는 수동 등록(`RegisterType`·`RegisterHasIdMessage`·`RegisterGenericConstruction`)이 채우고 CLR 은 이를 **첫 사용 직전**에 지연 실행하므로, 프로토콜 DLL·서버 DLL 을 분리한 구성에서 서버가 프로토콜 타입을 `typeof` 로만 참조하면 첫 프레임이 정확히 이 예외를 맞는다 — 수신 전용 프로세스는 시작 시 `RegisterAssembly` 로 준비하라.

예외 계약: 등록(`RegisterHasIdMessage`·`RegisterGenericConstruction` 등)은 **캐시를 채우기 전에** 거부 조건(타입 중복·generic 플래그 오용·와이어 id 중복·HasId id 의 NonId 플래그)을 검증한다 — 거부되면 `InvalidOperationException` 이고 캐시는 오염되지 않는다(KI-11). 미등록·계약 미구현 타입의 `Serialize<T>`·`Deserialize<T>` 는 필요한 멤버를 안내하는 `InvalidOperationException` 을 던진다 — CLR 이 타입별로 영구 캐싱하는 `TypeInitializationException` 이 아니며, 등록 전에 캐시를 먼저 건드렸더라도 이후 델리게이트 등록(`RegisterHasIdMessage<T>(…)`, `RegisterNonIdMessage<T>(…)`)으로 복구된다. 리플렉션 등록 경로(`RegisterHasIdMessage<T>()`·`RegisterNonIdMessage<T>()`·`RegisterGenericConstruction<T>`)는 직렬화 델리게이트 부재를 나중 NRE 가 아니라 **등록 시점**에 같은 예외로 알린다. 백레퍼런스 판독은 컨텍스트가 복원한 인스턴스가 멤버 정적 타입과 호환되는지 검사해, 베이스 타입 멤버로 먼저 기록된 인스턴스를 파생 타입 멤버가 읽는 조합에서 블라인드 `InvalidCastException` 대신 원인과 해법을 안내하는 `InvalidDataException` 을 던진다(KI-34).

진단 계약(생성기, 하위 호환 추가): `MSGPROT019` — 메시지 타입 또는 컨테이닝 타입이 `private`·`protected` 라 모듈 수준 `[ModuleInitializer]` 를 방출할 수 없음(그대로 두면 사용자가 고칠 수 없는 CS8814). `internal`·`public`·`protected internal` 은 허용. `MSGPROT021` — 컬렉션 멤버의 원소 타입이 와이어 바이트를 하나도 갖지 않음(멤버 없는 `struct`): 하한이 0 이라 길이 가드가 성립하지 않고 그 타입의 프레임이 전부 절단으로 거부되므로 생성 시 차단한다(감사 MP-ARCH-001). `MSGPROT020` — 사용자 멤버 이름이 생성 멤버(`MessageId`·`LayoutFingerprint`·`WireLayout`·`Initialize`·`Serialize`·`Deserialize`·4개 헬퍼 접두 `__WritePayload_`·`__PopulatePayload_`·`__ReadPayload_`·`__CreateInstance_`)와 시그니처까지 충돌. 일반 `__` 이름(`__version` 등)은 예약이 아니다. `ref struct` 메시지는 기존 `MSGPROT010` 사유에 추가됐다. 키워드 식별자 멤버(`@event`)는 생성 코드에서 verbatim `@` 로 방출된다. **3.4.0 추가**: `MSGPROT022` — `Dictionary`/`HashSet` 키(요소) 타입이 정렬 가능하지 않아 와이어 순서를 결정적으로 정할 수 없음([ADR-0012](../05-Decisions/ADR-0012-collection-member-types.md)); `MSGPROT023` — `[VarInt]` 가 `int`/`uint`/`long`/`ulong` 밖 멤버에 붙음([ADR-0011](../05-Decisions/ADR-0011-varint-integer-encoding.md)). 둘 다 Error 이며 생성은 발행되지 않는다. **3.5.0 추가**: `MSGPROT024` — 어셈블리 `[assembly: MessageProtocolScope("…")]` 의 id 가 비어 있거나 공백 문자열 — 그대로 두면 모듈 초기화 중 예외(타입 초기화 실패)가 되므로 생성 시 차단하고, 그 어셈블리의 등록은 기본 스코프로 폴백해 방출한다([ADR-0013](../05-Decisions/ADR-0013-multi-protocol-scopes.md)).

## 스트리밍·시퀀스 입출력 (MP-F03 · 3.6.0)

완결 버퍼 없이 대용량 프레임을 주고받는 **동기** 진입점. **와이어·카탈로그·지문·기존 경로 바이트 불변**이며 프레임 길이 접두사를 도입하지 않았다 — 길이는 호출자(전송 계층)가 소유한다([ADR-0014](../05-Decisions/ADR-0014-streaming-entry-points.md)).

| API | 설명 |
| --- | --- |
| `Serialize<T>(T, IBufferWriter<byte>)` · `Serialize(object, IBufferWriter<byte>)` | **원자적** sink 직렬화 — payload 를 먼저 `ArrayPool<byte>` 스크래치에 쓰고, 성공한 뒤 완성 프레임을 `IBufferWriter<byte>.Write` **한 번**으로 복사한다. 직렬화가 실패하면 sink 에 **아무 바이트도 남지 않는다**(부분 프레임 없음). 바이트는 `Serialize<T>(T)` 와 동일하고, sink 로의 복사는 정확히 1회다 |
| `MessageBufferWriter.Create(IBufferWriter<byte>, int maxNestingDepth = 64)` | 수동 구현·직접 조립용 sink 모드 writer. `IsStreaming` 으로 판별하고 `Complete()` 로 커밋한다. **원자적이지 않다** — 청크가 차는 대로 sink 에 커밋하므로 실패한 프레임의 이미 커밋된 앞부분이 sink 에 남을 수 있다. 프레임 경계는 호출자 소유이므로, 호출자가 그 프레임을 통째로 폐기하고 다음 프레임을 이어 쓴다(전송 계층은 자기 프레임 길이로 불완전함을 판별한다). 이 모드에서 `WrittenSpan`·`Capacity`·`GetSpan`·`Advance`·`PatchInt32`·`ToArray`·`ToPooledBuffer` 는 `NotSupportedException`(프레임 버퍼 전용 표면 — 빈 결과를 돌려줘 유실을 숨기지 않는다), `Complete()` 이후 쓰기도 예외 |
| `Deserialize<T>(ReadOnlySequence<byte>)` · `Deserialize(ReadOnlySequence<byte>)` | 단일 세그먼트는 `First.Span` 을 그대로 읽고(코드 경로 속성 — 반환 바이트·할당은 다중 세그먼트와 구별되지 않는다), 다중 세그먼트는 `ArrayPool` 로 정확히 한 번 선형화한 뒤 반환한다. 시퀀스 전체를 한 프레임으로 간주한다(빈 시퀀스 `ArgumentException`) |
| `TryDeserialize<T>(ReadOnlySequence<byte>, int frameLength, out T value, out long bytesNeeded)` (+object) | 프레임 길이를 아는 비예외 진입. `data.Length < frameLength` 면 **파싱을 시작하지 않고** `DeserializeStatus.NeedMoreData` 와 `bytesNeeded` 만 돌려준다. 충분하면 정확히 `frameLength` 바이트만 읽고 `Success`. `frameLength` 가 상한(`2146435071`)을 넘거나 0 이하면 호출자 오류로 `ArgumentOutOfRangeException` — `bytesNeeded` 는 항상 상한 안의 값이다 |
| `DeserializeFromStream<T>(Stream)` · `DeserializeFromStream<T>(Stream, int frameLength)` (+object) | 스트림에서 프레임 하나. `frameLength` 생략 시 EOF 까지(doubling 버퍼) 읽으므로 **파일·아카이브처럼 스트림이 프레임 경계에서 끝나는 경우에만** 쓴다 — 프레임이 둘 이상 들어 있으면 뒤 프레임까지 조용히 소비한다. 정확히 그 바이트만 읽고, 스트림이 먼저 끝나면 `EndOfStreamException`(부분 프레임은 정상 반환값이 아니다 — 부분 **도착**은 `MessageStreamReader` 가 담당) |
| `MessageStreamReader(Stream, bool leaveOpen = false, int initialCapacity = 256)` | 풀링 버퍼를 재사용하는 프레임 리더. `TryReadFrame<T>(int frameLength, out T)` 가 부족하면 `NeedMoreData`(도착분 보존, `BufferedBytes`/`NeededBytes` 노출)를, 성공하면 프레임을 소비하고 값을 돌려준다. **닫힌 스트림(EOF)도 `NeedMoreData`** 다 — 리더는 EOF 와 "아직 안 옴"을 구별하지 못하므로 전송 계층의 종료 신호로 판별한다. 부분 읽기 중 다른 길이를 넘기면 `InvalidOperationException` |
| `DeserializeStatus` | `Success`/`NeedMoreData` — 부분 읽기를 **예외가 아닌 상태**로 표현한다 |

계약: **송신 경로는 둘이고 계약이 다르다.** 일상 경로는 `MessageSerializer.Serialize(T, IBufferWriter<byte>)` 하나다 — 완성 프레임만 sink 에 도달하므로 실패해도 부분 프레임이 남지 않고, 호출자는 sink 수명만 관리한다. `MessageBufferWriter.Create(sink)` 직접 조립은 저수준 경로다 — 청크가 차는 대로 커밋되므로 실패 시 부분 프레임이 남을 수 있고, **호출자가** 프레임 경계를 기준으로 그 프레임을 폐기하고 다음 프레임을 이어 쓴다(전송 계층 프레임 길이로 불완전한 프레임을 판별). `ProtocolScope` 는 sink 오버로드를 노출하지 않는다(스코프 인지가 필요한 호출자는 `MessageSerializer.Serialize(object, IBufferWriter<byte>)` 와 스코프 생성 코드를 쓴다).

신규 경로도 기존 진입 분류를 그대로 따른다 — 빈 입력 `ArgumentException`, 프레임 중간 EOF `EndOfStreamException`, 헤더·와이어 불법과 NonId 잔여 바이트 `InvalidDataException`, 상한 초과 `frameLength` `ArgumentOutOfRangeException`. `NeedMoreData` 는 "아직"이고 나머지는 "틀렸다"다. sink 모드 writer는 `PatchInt32` 가 없으므로 길이 되돌림 패치가 필요한 호출자는 기존 `byte[]` 경로를 쓴다. `PipeWriter`·비동기 API 는 3.6.0 범위 밖(전송 계층의 비동기 표면과 함께 설계).

할당 실측(`StreamingSerializationTests`, net8.0·net9.0, 풀 더운 상태): 1MB payload 를 **미리 확보한**(`new ArrayBufferWriter<byte>(1MB + 4096)`) sink 로 보내는 원자적 경로의 스레드 할당 증가 **0바이트**(스크래치 rent/return 만 있고 GC 힙 할당 없음), `byte[]` 경로 **1,048,816바이트**, sink 를 기본 크기로 새로 만들면 그 sink 자체 성장분 **4,194,384바이트**(라이브러리가 아니라 목적지가 할당). 세 경우의 프레임 바이트는 동일하다. 생성기는 모든 메시지에 `Serialize(T, IBufferWriter<byte>)`·`Deserialize(ReadOnlySequence<byte>)` 오버로드를 추가 방출하고, 본문은 기존 `SerializerCache<T>` 델리게이트를 호출한다(와이어 생성 로직 중복 없음).

## 생성기 진단 위치·메시지 (MP-F07 · 3.6.0)

진단이 고칠 곳을 직접 지목한다(공개 런타임 표면·생성 코드 바이트 불변, [Feature-Spec F18](../02-Architecture/Feature-Spec.md)). `MSGPROT005`·`MSGPROT013`·`MSGPROT018` 은 `[Message]` 의 **해당 생성자 인자**(`id: 16777216` 같은 이름 인자 포함)에, `MSGPROT001` 은 타입 식별자에, `MSGPROT002` 는 `partial` 이 아닌 **컨테이닝 타입**에 스쿼글을 놓는다(해석 실패 시에만 타입 위치로 폴백). `MSGPROT001`/`MSGPROT002` 메시지는 수정 방법을 문장으로 지시한다. 나머지 진단의 ID·위치·심각도는 불변.

CodeFixProvider 는 **도입하지 않았다** — `Microsoft.CodeAnalysis.Workspaces.Common` 의존성과 IDE 전용 어셈블리 배포가 Unity 6.0(Roslyn 4.3) 의존성 부담 대비 이득보다 크다(위치·메시지 개선이 같은 목표를 의존성 0으로 달성). 생성기는 **이미 `IIncrementalGenerator`** 이므로 incremental 전환도 해당 없고 지원 SDK·Roslyn 최소 버전(`RoslynAnalyzerApiVersion` 4.3.0)은 불변이다. 카탈로그 수 정정: 릴리스 노트·문서의 "19종" 은 stale — 실제 **22종**(Shipped 16 + Unshipped 6)이며, 신규 골든 테스트가 두 파일과 descriptor 표를 대조한다.

## 죽은 API 감사 (2026-09-08)

| 멤버 | 상태 |
| ---- | ---- |
| `PooledBuffer.Empty`·`Memory`·`UnsafeArraySegment` | 무참조(이 저장소·DS_RPC) — `[Obsolete]` 마킹, 다음 major 제거 후보 |
| `MessageBufferWriter.GetSpan` | **DS_RPC 가 사용 중**(`HubSessionFactory` 프레임 버퍼 복사) — 제거 불가. 주의: 반환된 span 은 호출 시점 버퍼의 뷰라 이후 `EnsureCapacity`·증설이 일어나면 옛 배열을 가리킨다 — 쓰기 직후 증설 없이 사용해야 한다 |
| `MessageBufferWriter.PatchInt32`·`Capacity` | 감사 원장의 '미참조' 주장과 달리 `WriterGrowthTests`(KI-7) 가 사용·검증 중 — 유지 |
| `MessageCategory.CategoryMask` | 무참조이나 `[Flags]` 조합 해석 함정과 묶인 정책 결정 대기 항목 — F2 함정 문서화로 충분, 마킹 보류 |

흐름·스펙: [Feature-Spec](../02-Architecture/Feature-Spec.md). 구조: [Overview](../02-Architecture/Overview.md).

## 관련

- [Packages](./Packages.md)
- [GLOSSARY](../00-AI/GLOSSARY.md)
