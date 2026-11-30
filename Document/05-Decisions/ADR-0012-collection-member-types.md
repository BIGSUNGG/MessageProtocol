---
project: DS_MessageProtocol
type: adr
status: accepted
tags: [adr, wire-format, collections, determinism, security]
updated: 2026-12-01
---

# ADR 0012: 컬렉션·널러블 멤버 타입 — 결정적 순서와 개수 상한

## Status

Accepted (2026-11-29) — 구현 MP-F08, 버전 3.4.0 (minor)

**Amended (2026-12-01, 3.6.3).** 감사 결과 두 결정을 뒤집었다 — 읽기의 중복 허용(§2)과 개수 상한의 범위(§4.1). 두 변경 모두 **와이어 바이트를 바꾸지 않고** 이 라이터가 만들 수 없는 프레임(중복·비오름차순·상한 초과)을 거부하는 쪽으로만 움직인다. 상한 초과 거부는 3.4.0 이전에 성공하던 큰 `T[]`·`List<T>` 프레임을 이제 거부하므로 §4.1 의 3.4.0 판단을 명시적으로 폐기한다.

**Amended (2026-12-01, 3.6.5).** `ReadFrameBoundedCollectionLength()` 가 프레임 경계를 직접 검사한다 — 접두사가 `Remaining` 을 넘으면 `EndOfStreamException` 으로 거부한다(MP-SEC-003). 생성 판독의 선검사와 같은 조건·같은 예외이며 와이어 바이트·지문·골든 카탈로그는 불변이다.

## Context

`Dictionary<TKey,TValue>`, `HashSet<T>`, `T?`(값 타입 널러블) 멤버는 2.x 재작성 이후 줄곧 `MSGPROT006`(Error)으로 거부됐다. 실사용에서 가장 자주 요청되는 두 타입이 dictionary 와 nullable 이고, 사용자는 `List<KeyValuePair<…>>` 나 `HasValue`+`Value` 분리 멤버로 우회하고 있었다 — 와이어가 커지고, `null` 과 "빈 값" 을 구분하려고 별도 bool 멤버를 두는 코드가 양쪽에 생긴다.

순진하게 `Dictionary` 를 그대로 순회하며 쓰면 **같은 데이터가 다른 바이트**가 된다: `Dictionary` 의 열거 순서는 계약이 아니고 삽입·삭제 이력과 런타임 구현에 의존한다. 그러면 같은 메시지의 프레임이 두 피어에서 달라져 바이트 비교·캐시·해시·[ADR-0010](ADR-0010-Layout-Fingerprint.md) 드리프트 검사가 모두 의미를 잃는다. 그래서 이 ADR 의 핵심 결정은 "지원한다"가 아니라 **"어떤 순서로 쓰는가"** 다.

동시에 컬렉션은 적대적 프레임의 고전적 공격면이다: 개수 접두사 하나를 `int.MaxValue` 로 위조하면 4바이트 프레임이 수 GB 할당을 시도한다(`List<T>` 경로는 남은 버퍼 대조로 이미 막지만, 그 검증은 "요소 최소 크기 × 개수 ≤ 남은 바이트" 라는 하한 추정에 의존한다).

## Decision

### 1. 와이어 레이아웃

| 멤버 타입 | 레이아웃 |
| --------- | -------- |
| `Dictionary<TKey,TValue>?` | `int32 count` (`-1` = null) + `count` 개의 **(key payload, value payload)** 쌍 |
| `HashSet<T>?` | `int32 count` (`-1` = null) + `count` 개의 element payload |
| `T?` (값 타입) | `byte tag` — `0` = null, `1` = 값 있음 — 값이 있으면 `T` payload |

- 정수·문자열·중첩 객체 등 각 요소의 payload 는 기존 규칙을 그대로 따른다(재귀). `[VarInt]` 는 중첩 구조체 멤버에서도 각자의 인코딩으로 적용된다([ADR-0011](ADR-0011-varint-integer-encoding.md)).
- `count` 는 **little-endian**. `-1` 만 null 이고 `0` 은 빈 컬렉션이다 — 음수(`-2` 이하)는 규약 위반이므로 읽기에서 `InvalidDataException`.
- 널러블 태그 `0`/`1` 외의 값은 `InvalidDataException`. 참조 타입의 `T?`(널러블 애노테이션)는 종전과 같이 `string`·`List<T>` 등의 자체 null 규약을 쓴다 — 태그가 붙지 않는다.

### 2. 결정적 순서 (계약)

- **Dictionary**: 엔트리를 **키 오름차순**으로 정렬해 기록한다.
- **HashSet**: 요소를 **오름차순**으로 정렬해 기록한다.
- 비교자는 키/요소 타입이 `string` 이면 **`StringComparer.Ordinal`**, 그 밖에는 **`Comparer<T>.Default`** 다. 문자열에 culture 비교를 쓰면 같은 데이터가 로캘에 따라 다른 바이트가 되므로(터키어 i, 정규화 차이) 문화권 독립 비교를 계약으로 고정한다. 비문자열 키는 타입 자신의 `IComparable` 을 따르므로(숫자·enum 은 문화권 독립), 사용자 struct 의 `CompareTo` 가 문화권 의존이면 피어 간 바이트 일치 책임은 그 키 타입에 있다.
- 정렬 결과 **비교자가 같다고 판정한 서로 다른 키(또는 요소)가 있으면 쓰기에서 `InvalidOperationException`** 이다. 조용히 아무 순서나 쓰면 "결정적"이라는 계약이 거짓이 되고, 프레임이 프로세스마다 달라진다. 메시지: `Dictionary '<member>' has two keys that compare equal under the wire ordering comparer…`.
- **읽기에서도 순서 계약을 검증한다** (3.6.3, `MP-ARCH-016`). 각 엔트리를 직전 키/요소와 같은 비교자로 비교해 결과가 `>= 0` 이면 — 즉 **중복이거나 내림차순이면** — `InvalidDataException` 이다. 쓰기 쪽이 이미 정렬·중복 거부를 강제하므로 이런 프레임은 이 라이터가 만들 수 없고, 조용히 받아주면 dictionary 는 값이 조용히 덮이고(`dict[key]=value` 가 마지막 값 승리) set 은 요소가 사라져 **손상 프레임이 정상 데이터처럼 보인다**. 검증 비용은 엔트리당 비교 1회다. 테스트: `duplicate_dictionary_keys_are_rejected`, `descending_dictionary_keys_are_rejected`, `string_keys_must_be_ascending_in_the_ordinal_order`, `duplicate_set_elements_are_rejected`, `descending_set_elements_are_rejected`, 정상 프레임 수용 `ascending_entries_from_the_writer_still_round_trip`, 되돌림 프로브 `generated_read_code_enforces_the_ascending_contract`.
- 키는 **정렬 가능**해야 한다: `IComparable<T>` 를 구현한 타입, 정렬 가능한 프리미티브·enum, 또는 그 널러블. 그 밖(배열, 비교 불가능한 클래스/구조체)은 컴파일 타임 **`MSGPROT022`**(Error)로 거부한다 — 런타임 예외로 미루지 않는다.

### 3. 지원 범위

- 지원: **구체** `System.Collections.Generic.Dictionary<TKey,TValue>`, `System.Collections.Generic.HashSet<T>`, `System.Nullable<T>`.
- 미지원(종전대로 `MSGPROT006`): `IDictionary<,>`, `IReadOnlyDictionary<,>`, `ISet<T>`, `ConcurrentDictionary<,>`, `SortedDictionary<,>`, `SortedSet<T>`, 사용자 정의 컬렉션 타입. 인터페이스 멤버를 허용하면 역직렬화 시 구체 타입을 정할 수 없고(생성기가 임의 타입을 고르는 것 = 조용한 계약), 정렬 컬렉션은 자체 비교자 의미가 와이어 순서와 충돌한다. 필요해지면 별도 ADR.
- 중첩 조합은 자유롭다: `List<Dictionary<int,string>>`, `Dictionary<int,int[]>`, `List<int?>`, `Dictionary<int,SelfMapNode>` 등(요소 타입이 재귀적으로 지원되면 된다).

### 4. 역직렬화 안전장치

1. **개수 상한** — `MessageBufferReader.DefaultMaxCollectionLength = 1_000_000`. **모든** 컬렉션 멤버(`Dictionary`·`HashSet`·`T[]`·`List<T>`)가 `ReadCollectionLength()` 로 접두사를 읽고, 초과 시 **할당 전에** `InvalidDataException` 으로 실패한다. 상한은 리더 단위로 조정 가능하다: `new MessageBufferReader(buffer, maxNestingDepth, maxCollectionLength)` / `MessageBufferReader.MaxCollectionLength`. 기본값은 "정상 메시지에는 충분하고 위조 접두사로는 터무니없이 작은" 값으로 골랐다.
   - 3.4.0 은 `T[]`·`List<T>` 를 상한 밖에 두었다("기존에 성공하던 큰 프레임을 거부하면 파괴적 변경"). 3.6.3 은 그 판단을 **폐기**한다(`MP-SEC-002`): 상한 밖 경로가 남아 있는 한 "남은 버퍼 대조" 만으로는 위조 접두사를 막을 수 없고, 상한을 낮춘 소비자(예: 1,000)는 dictionary/set 만 방어되고 배열·List 는 그대로 뚫렸다. 방어의 일관성이 프레임 호환성보다 우선이며, 100만 개를 넘는 배열/List 를 실제로 쓰는 소비자는 리더 상한을 올리면 된다(예외 메시지가 생성자 사용법을 안내한다). 회귀 테스트: `array_and_list_lengths_are_held_by_the_collection_cap`, `array_length_above_the_default_cap_throws_before_allocating`, `CollectionGuardTests` 의 `…_above_the_default_cap_…` 케이스.
   - 3.6.4 는 이 상한의 **적용 범위를 원소 타입으로 좁힌다**: 원소가 1바이트 고정인 `byte`/`sbyte` 컬렉션(`byte[]`·`sbyte[]`·`List<byte>`·`List<sbyte>`)은 `ReadFrameBoundedCollectionLength()` 로 읽어 상한을 적용하지 않는다. 근거: 원소가 1바이트 고정이라 할당이 프레임 잔여 바이트에 비례하므로 상한이 막을 증폭이 없다. 반대로 상한을 적용하면 정상적인 1MB+ 바이너리 페이로드가 거부된다 — DS_RPC 는 모든 호출 파라미터를 `byte[]` 로 직렬화하므로 3.6.3 은 실사용 회귀였다(3.6.2 핀에서는 통과, 3.6.3 핀에서 100% 실패). 그 밖의 원소 타입(문자열·중첩 메시지·컬렉션·`byte` 기반 enum)은 상한을 유지한다 — `byte` 기반 enum 은 와이어 1바이트지만 예외 근거가 원소 타입 자체에만 있으므로 대상이 아니다. 회귀 테스트: `byte_array_payload_above_the_default_cap_round_trips`, `byte_list_payload_above_the_default_cap_round_trips`, `only_byte_element_collections_skip_the_count_cap`(방출 텍스트), 되돌림 프로브로 1.5MB 왕복 테스트가 실패함을 확인. 3.6.5 부터 이 멤버가 접두사 `> Remaining` 을 **스스로** `EndOfStreamException` 으로 거부한다 — 생성 판독의 선검사와 같은 조건·같은 예외라 손으로 쓴 판독도 같은 경계를 받는다(MP-SEC-003). `Memory<byte>`/`ReadOnlyMemory<byte>` 멤버는 지원하지 않으며 생성 시 `MSGPROT006` 이다(3.6.5 문서 정정).
2. **남은 버퍼 대조** — `count × (키 최소 와이어 + 값 최소 와이어) > Remaining` 이면 `EndOfStreamException`. 최소 크기 계산은 기존 `GetMinimumElementWireSize` 를 재사용하며, dictionary/set 은 4(길이 접두사), `T?` 는 `1 + T`, `[VarInt]` 멤버는 1 로 계산한다(하한이어야 하므로).
3. **0바이트 엔트리 거부** — 키·값(또는 요소)의 최소 와이어 합이 0 이면 위 대조가 성립하지 않으므로 컴파일 타임 `MSGPROT021`(Error).
4. **참조·널러블 키의 null 거부** — 참조 타입 키를 읽어 `null` 이거나 값 타입 널러블 키의 태그가 `0`(`HasValue == false`)이면 `InvalidDataException`(dictionary 는 null 키를 허용하지 않는다). 이 두 경우 모두 런타임 `ArgumentNullException` 이 아니라 손상 프레임 예외로 분류한다.
5. **깊이 가드** — dictionary/set value 로 자기 자신을 참조하는 값 타입(struct)은 기존 중첩 깊이 가드(`EnterNestedObject`/`LeaveNestedObject`)가 감싼다. 200단계 사슬은 `InvalidOperationException` 으로 실패하고 스택 오버플로로 죽지 않는다.

### 5. 계약 노출

- 지문 토큰(ADR-0010 정규 문자열): 컬렉션형이 `dictionary` / `set` / `nullable`, 제네릭 인자는 dictionary 의 `키+값`, set 의 요소, nullable 의 underlying.
- 기존 지문은 **하나도 바뀌지 않는다** — 이 타입들은 3.3.x 에서 `MSGPROT006` 이라 지문에 등장한 적이 없으므로 새 토큰과 충돌할 수 없다.
- `MessageContract`/골든 스냅샷 스키마는 그대로다(신규 메시지 행만 추가된다).

### 6. 버전 정책

**3.4.0 (minor).** 이 타입들을 쓰는 메시지는 3.4.0 이전에는 **컴파일되지 않았으므로**, 기존에 배포된 프레임·지문·골든과 충돌하는 경우가 존재할 수 없다. "기존 레이아웃 불변" 이 성립한다. 반대로 3.4.0 에서 컴파일한 새 메시지를 3.3.x 피어가 받으면 그 타입 자체가 없어 배달 단계에서 실패한다(프레임 해석 이전의 문제이므로 이 ADR 범위 밖 — 배포 순서로 해결한다).

**소스 호환 예외 — 비-널러블 튜플.** 3.3.x 는 `(int A, string B)` 튜플 멤버를 컴파일하고 `Item1`/`Item2` 필드로 조용히 직렬화했다(이름 없는 멤버를 와이어에 싣는 계약 위반). 3.4.0 은 `IsTupleType` 을 **`MSGPROT006`(Error)** 으로 거부한다. 이는 **의도된 소스 호환 파괴**다 — 마이그레이션은 튜플을 이름 있는 멤버로 펼치고, 기존 프레임을 계속 읽어야 하면 선언 순서를 `Item1`, `Item2`, … 와 같게 유지한다. 널러블 튜플 `(int A, string B)?` 는 3.3.x 에서 이미 `MSGPROT006` 이었다.

**소스 호환 예외 — `WireLayout` 멤버 이름.** 3.4.0 은 모든 생성 타입에 `public const string WireLayout` 을 방출한다(ADR-0011). 3.3.x 에서 정상 컴파일되던 같은 이름의 사용자 멤버는 이제 `MSGPROT020`(Error) 이다 — 마이그레이션은 해당 멤버를 리네임하는 것이다(`LayoutFingerprint` 는 3.3.x 부터 이미 예약).

## Alternatives considered

- **삽입 순서 보존.** `Dictionary` 는 삽입 순서를 보존하지 않는다(내부 버킷·재해시·삭제 후 재삽입). "삽입 순서" 를 계약으로 만들려면 별도 순서 목록을 와이어에 넣어야 하고, 그러면 dictionary 가 list+index 두 배 크기가 된다. 기각.
- **정렬 없이 해시 순서로.** 런타임·프로세스마다 달라진다(문자열 해시 무작위화). 즉시 기각.
- **`SortedDictionary` 만 지원.** 사용자가 타입을 바꿔야 한다 — 실제 요청은 `Dictionary` 였다.
- ~~**중복 키를 `InvalidDataException` 으로 거부.**~~ 3.4.0 은 "마지막 값 승리" 를 택했다: 서버가 같은 키를 두 번 보내는 것은 흔한 패턴이고 결정성 계약은 쓰기에서 지켜진다고 봤다. **3.6.3 이 이 대안을 채택했다**(`MP-ARCH-016`) — 이 라이터는 중복 키를 애초에 만들 수 없으므로, 그런 프레임은 손상·제3자 생성이며 조용히 덮어쓰는 것이 오히려 데이터 손실을 감춘다. 와이어 바이트는 그대로고 수용 범위만 좁아진다.
- **개수 상한을 메시지별 속성으로.** 상한은 신뢰 경계의 성질이지 메시지의 성질이 아니다. 리더 단위(수신 측 정책)가 맞다. 기각.

## Consequences

- Dictionary/set 직렬화는 정렬 때문에 `O(n log n)` 이고, 쓰기마다 `KeyValuePair<TKey,TValue>[]` 하나와 `Array.Sort` 에 넘기는 비교 람다의 클로저·`Comparison<T>` 델리게이트를 할당한다(`Dictionary<TKey,TValue>.CopyTo` 는 netstandard2.1 공개 API 가 아니어서 `foreach` 로 채운다). 집합 쓰기는 `HashSet<T>.CopyTo` + `Array.Sort(T[], IComparer<T>)` 라 배열만 할당한다. 프레임 단위 메시지에서 n 은 작고, 대신 바이트 결정성이 확보된다.
- 읽기 쪽은 개수 상한 덕분에 위조 접두사로 거대 할당을 유도할 수 없다. 반대로 **정당하게 100만 개를 넘는** dictionary/set 은 리더 상한을 올려야 한다(예외 메시지가 생성자 사용법을 안내한다).
- 비교자 규칙(`string` → Ordinal)은 공개 계약이다 — 바꾸면 기존 dictionary/set 프레임의 바이트 순서가 바뀌므로 지문·바이트 비교가 깨진다.
- `MSGPROT022`·`MSGPROT021`·`MSGPROT006` 세 진단이 이 표면의 경계를 정의한다: 정렬 불가 키 / 0바이트 엔트리 / 미지원 컨테이너.
- `T?` 태그 1바이트는 `bool HasValue + T` 두 멤버로 우회하던 종전 패턴과 와이어 크기가 같고(둘 다 1바이트 태그), 대신 선언이 하나로 줄고 `null` 표현이 타입에 담긴다.
