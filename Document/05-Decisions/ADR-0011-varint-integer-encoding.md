---
project: DS_MessageProtocol
type: adr
status: accepted
tags: [adr, wire-format, integers, encoding, varint]
updated: 2026-11-29
---

# ADR 0011: 옵트인 varint 정수 인코딩

## Status

Accepted (2026-11-29) — 구현 MP-F09, 버전 3.4.0 (minor)

## Context

정수 멤버는 지금까지 전부 고정폭이다 — `int`/`uint` 4바이트, `long`/`ulong` 8바이트 ([Feature-Spec](../02-Architecture/Feature-Spec.md) F3, `MessageBufferWriter.WriteInt32`). 실제 메시지는 작은 값이 압도적이다: id·개수·플래그·enum-like 코드는 대부분 0~100 범위라 1바이트면 충분한데 4~8바이트를 쓴다. 같은 페이로드를 MessagePack 으로 인코딩하면 77바이트가 나오는 메시지가 이 라이브러리에서는 100바이트가 넘는다는 측정(`README.md` 의 비교표)이 이 공백을 드러냈다.

동시에 [ADR-0006](ADR-0006-No-Schema-Evolution.md) 때문에 기존 메시지의 와이어 레이아웃은 **동결**이다. 인코딩을 전역으로 바꾸면 모든 프레임이 깨지고, 3.3.x 피어와는 아무것도 주고받을 수 없다. 그래서 이 결정의 핵심은 "인코딩을 추가하는가"가 아니라 **"어떻게 기존 바이트를 한 개도 바꾸지 않고 추가하는가"** 였다.

## Decision

1. **멤버 단위 옵트인.** 새 속성 `[VarInt]`(`MessageProtocol.VarIntAttribute`, `Field | Property`, `AllowMultiple = false`, `Inherited = false`)를 `int`/`uint`/`long`/`ulong` 멤버에 붙인 멤버만 가변 길이로 기록한다. 속성이 없는 멤버와 속성이 없는 메시지는 **바이트 단위로 종전과 동일**하다 — 3.4.0 으로 올려도 기존 프레임·기존 지문·기존 골든 스냅샷이 전부 그대로다.
2. **부호 있는 정수는 ZigZag 후 base-128(LEB128).** `int` → `uint`: `(uint)((value << 1) ^ (value >> 31))`, `long` → `ulong`: `(ulong)((value << 1) ^ (value >> 63))`. 매핑 결과 `0 → 0`, `-1 → 1`, `1 → 2`, `-2 → 3` 이고, 작은 절댓값이 작은 부호 없는 값이 된다. 부호 없는 정수는 변환 없이 그대로 base-128 로 쓴다.
3. **바이트 레이아웃 = 7비트/바이트, 최상위 비트는 계속 비트.**

   | 타입 | 최대 바이트 | 마지막 바이트 허용 비트 | 값 범위 |
   | ---- | ---------- | ---------------------- | ------- |
   | `int` / `uint` | 5 | 하위 4비트만 (`value <= 0x0F`) | 32비트 |
   | `long` / `ulong` | 10 | 하위 1비트만 (`value <= 0x01`) | 64비트 |

   각 바이트는 `(value & 0x7F) | 0x80`(계속) 또는 `value & 0x7F`(마지막), 하위 7비트부터 채운다. 마지막 바이트에 값 폭을 넘는 비트가 있거나, 마지막 허용 바이트에도 계속 비트가 남아 있으면 `InvalidDataException` 이다. 절단된 입력은 `EndOfStreamException` 이다 — 손상·적대 프레임이 조용히 잘린 값으로 복호되지 않는다.
4. **인코딩은 계약의 일부다.** 생성기는 와이어 순서의 각 멤버에 대해
   - `member.UsesVarInt` 이면 지문 정규 문자열의 멤버 토큰 뒤에 `:varint` 를 덧붙이고,
   - 그 외에는 아무것도 덧붙이지 않는다.

   즉 `[VarInt]` 를 붙이거나 떼는 것만으로 `LayoutFingerprint` 가 바뀐다. 4바이트 고정폭과 1~5바이트 varint 는 같은 선언이라도 서로 파싱할 수 없으므로, 두 피어의 인코딩 합의는 지문 대조([ADR-0010](ADR-0010-Layout-Fingerprint.md))로 검출한다. 기존 지문은 **하나도 바뀌지 않는다**(토큰이 추가되는 것은 옵트인 멤버뿐).
5. **사람이 읽는 노출면도 함께 방출한다.** 모든 생성 메시지 타입은 `public const string WireLayout = "Name:Type:varint|fixed;…";` 를 갖고, `MessageCatalog.GetWireLayout(uint messageId)` 가 리플렉션으로 읽어 준다(미등록이면 `null`). 지문이 "계약이 바뀌었는가"를 해시로 답한다면 `WireLayout` 은 "정수 멤버가 어떻게 인코딩되는가"를 말로 답한다 — 피어 버전이 어긋났을 때 운영자가 가장 먼저 보는 정보가 인코딩이다. 루트 페이로드의 멤버만 나열하고 중첩 타입은 펼치지 않는다(중첩 변경은 지문이 이미 잡는다). `MessageContract`·골든 스냅샷 필드는 **늘리지 않았다** — 카탈로그 스키마 변경은 별도 결정이고, 이 정보는 이미 타입별 상수로 존재한다.
6. **`[VarInt]` 를 지원 타입 밖에 붙이면 컴파일 오류다.** `MSGPROT023`(Error) — enum·`short`·`decimal`·`string` 등에 붙이면 생성기가 명확한 진단으로 거부한다. enum 은 underlying 타입으로 직렬화되지만 "이 멤버를 varint 로" 라는 선택은 underlying 이 아닌 **선언 타입**의 성질로 판단한다(암묵 확장 없음 — 조용한 인코딩 변경 방지).
7. **중첩 구조체 멤버에도 그대로 적용된다.** 인코딩 분기는 `MemberMetadata` 수준(`MessageSerializeCodeEmitter.Member.EmitSerialize`/`EmitDeserialize`)에서 일어나므로, 값 타입 페이로드 헬퍼는 자기 멤버를 각자의 인코딩으로 기록한다. 반대로 `GetMinimumElementWireSize` 는 varint 멤버를 **1바이트**로 계산한다 — 하한이어야 하는 값이라 하한인 1 이 맞고, 4로 두면 합법 프레임이 거부된다.
8. **버전 정책: 3.4.0 (minor).** 기존 레이아웃·지문·바이트가 전부 불변이고 새 표면이 전부 옵트인이므로 파괴적 변경이 아니다. `[VarInt]` 를 쓴 메시지의 프레임은 3.3.x 가 해석할 수 없지만, 그 메시지 자체가 3.4.0 에서 처음 존재하는 계약이므로(이전에는 존재할 수 없었다) 구버전과 공유하던 데이터가 깨지는 경우는 없다. **롤백**도 같은 이유로 국소적이다: 속성을 떼면 프레임이 종전 고정폭으로 돌아간다(이때 지문도 종전 값으로 돌아온다).

### 레이아웃 예 (VarIntMessage)

```
VarIntMessage = { [VarInt] int Small, [VarInt] int Negative, [VarInt] uint Unsigned,
                  [VarInt] long Long, [VarInt] ulong ULong, int Fixed }
WireLayout = "Small:int:varint;Negative:int:varint;Unsigned:uint:varint;Long:long:varint;ULong:ulong:varint;Fixed:int:fixed"

모두 0 인 인스턴스: 4(헤더) + 1 + 1 + 1 + 1 + 1 + 4 = 13바이트
Small = 1        → Small 자리 1바이트 0x02 (ZigZag(1))
Small = 64       → 2바이트 0x80 0x01
Small = -1       → 1바이트 0x01
Unsigned = 300   → 2바이트 0xAC 0x02
ULong = 2^64-1   → 10바이트 FF ×9 + 0x01
```

## Alternatives considered

- **전역 스위치(모든 정수를 항상 varint).** 구현은 가장 단순하지만 모든 기존 프레임이 깨진다 — 4.0.0 + 전면 재생성 + 양쪽 동시 배포가 필요하고, 고정폭이 유리한 케이스(큰 값 위주, 랜덤 64비트 id)에서 오히려 손해다. 기각.
- **메시지 단위 속성(`[VarIntMessage]`).** 멤버별 선택이 불가능해 "이 id 만 1바이트로" 같은 실제 최적화를 못 한다. 기각.
- **가변 길이를 지문에서 제외.** 인코딩 불일치가 조용히 통과해 잘못된 값이 채워진다 — 드리프트 게이트의 목적과 정반대다. 기각.
- **`MessageContract` 에 인코딩 열 추가.** 카탈로그 스키마·골든 파일·`ContractSnapshotFile` 파서를 함께 바꿔야 하고, 이미 타입별 `WireLayout` 상수로 같은 정보가 있다. 기각(필요해지면 별도 ADR).

## Consequences

- 작은 값 위주의 메시지는 정수 페이로드가 4~8배 줄어든다. 큰 값(예: 랜덤 `ulong` id)은 8→10바이트로 늘어난다 — **옵트인**이므로 그런 멤버에는 붙이지 않는다.
- 인코딩·디코딩은 바이트 루프라 고정폭 `BinaryPrimitives` 복사보다 느리다 — 와이어 폭은 형식에서 결정적으로 계산되지만(작은 값 1바이트, 큰 값 5·10바이트), 지연 시간 수치를 재현할 수 있는 벤치가 저장소에 없어 배수 주장은 하지 않는다. 이 라이브러리의 사용처(프레임 단위 메시지)에서는 대역폭 절감이 우선한다.
- `[VarInt]` **속성 이름**은 생성 예약 이름이 아니다 — 사용자가 `VarInt` 라는 이름의 멤버를 가질 수 있다(속성은 타입 이름으로만 해석된다).
- `WireLayout`·`LayoutFingerprint` 는 **생성 예약 이름**이다 — 사용자 멤버가 같은 이름이면 `MSGPROT020`(Error). `WireLayout` 은 3.4.0 에서 새로 방출되므로, 3.3.x 에서 정상 컴파일되던 같은 이름의 멤버는 **의도된 소스 호환 파괴**다 — 3.4.0 마이그레이션에서 리네임한다(`LayoutFingerprint` 는 3.3.x 부터 예약).
- 지문 토큰 `:varint` 는 공개 계약이다. 토큰 이름을 바꾸면 옵트인 메시지의 지문이 전부 바뀐다.
- `MessageBufferReader`/`MessageBufferWriter` 에 8개의 공개 메서드(`WriteVarInt/WriteVarUInt/WriteVarLong/WriteVarULong`, `ReadVarInt/ReadVarUInt/ReadVarLong/ReadVarULong`)가 늘었다 — 수동 직렬화(`IMessageSerializable` 직접 구현)에서도 같은 규칙을 쓸 수 있게 하기 위한 것이다.
