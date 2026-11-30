---
project: DS_MessageProtocol
type: adr
status: accepted
tags: [adr, streaming, api, ibufferwriter, readonlysequence, framing]
updated: 2026-11-30
---

# ADR 0014: 스트리밍·시퀀스 입출력 — 호출자가 프레임 길이를 소유하는 무복사 경로

## Status

Accepted (2026-11-30) — 구현 MP-F03, 버전 3.6.0 (minor)

## Context

기존 진입점은 완결된 `byte[]`/`Span`/`Memory` 를 요구했다. 대용량 프레임(수십 KB~MB)을 소켓/파이프로 주고받는 호출자는 다음 비용을 직접 떠안았다.

- **송신** — 생성 코드가 `ArrayPool` 프레임 버퍼에 쓴 뒤 `ToPooledBuffer()`/`byte[]` 로 받아 전송 계층 버퍼로 **한 번 더 복사**한다.
- **수신** — 스트림/`ReadOnlySequence` 에서 프레임 하나를 꺼내려면 호출자가 연속 배열로 모아야 한다(다중 세그먼트는 필연적으로 복사).
- **부분 읽기** — 프레임이 아직 다 도착하지 않았을 때 "더 필요하다"를 표현할 수단이 예외(`EndOfStreamException`)뿐이었다.

와이어 형식에는 프레임 길이 접두사가 없다 — NonId 프레임은 헤더에 타입 정체성이 없어 **프레임 길이가 유일한 계약**이고(Feature-Spec F1), 길이 필드를 새로 넣으면 모든 기존 프레임의 바이트가 바뀐다(ADR-0004·ADR-0006 의 불변 계약 위반).

## Decision

### 1. 와이어는 그대로 두고, 프레임 길이는 호출자가 소유한다

프레임 길이 접두사를 도입하지 않는다. 스트림·시퀀스 진입점은 `frameLength` 를 **인자로 요구**한다(`TryDeserialize<T>(ReadOnlySequence<byte>, int frameLength, …)`, `DeserializeFromStream<T>(Stream, int frameLength)`, `MessageStreamReader.TryReadFrame<T>(int frameLength, …)`). 전송 계층(DS_Communication·DS_RPC)이 이미 프레이밍을 소유하므로 중복 계약을 만들지 않고, 기존 `byte[]` 경로의 바이트도 1비트도 바뀌지 않는다. `frameLength` 없이 쓰는 `DeserializeFromStream<T>(Stream)`(EOF 까지)와 `Deserialize<T>(ReadOnlySequence<byte>)`(시퀀스 전체)는 "이미 프레임 하나로 잘려 있다"는 호출자 주장을 그대로 받는다 — `Deserialize<T>(ref MessageBufferReader)` 가 경계를 호출자에게 맡긴 것과 같은 규율이다.

### 2. 송신은 두 경로 — 기본은 원자적, 저수준은 스트리밍

`MessageSerializer.Serialize<T|object>(…, IBufferWriter<byte>)` 는 **원자적**이다. payload 를 `ArrayPool<byte>` 스크래치 버퍼에 먼저 직렬화하고, 성공한 뒤 완성 프레임을 `IBufferWriter<byte>.Write` **한 번**으로 복사한다 — 직렬화가 실패하면 sink 에 **아무 바이트도 남지 않는다**. 비용은 풀 버퍼 rent/return 과 sink 로의 복사 1회이고, 정상상태(풀이 더운 상태·sink 용량 확보)의 GC 힙 할당은 **0바이트**다. (2026-11-30 리뷰 F1 개정: 초안은 이 진입점을 sink 모드 writer 로 직접 쓰면서 "`Dispose()` 는 미커밋 꼬리를 폐기한다(부분 프레임을 sink 에 남기지 않는다)"고 적었지만, 청크가 차는 대로 `Advance` 로 커밋하므로 4KB 를 넘긴 뒤 실패하면 앞부분이 sink 에 남는 것이 실측으로 확인됐다. 공개 계약을 문서로 약화하지 않고 구현을 계약에 맞췄다.)

`MessageBufferWriter` 의 **sink 모드**(`Create(IBufferWriter<byte>)`)는 저수준 조립 경로로 남는다. `Write*` 가 `IBufferWriter<byte>.GetSpan` 청크에 직접 쓰고 청크가 차는 대로 커밋하므로, 실패한 프레임의 이미 커밋된 앞부분이 sink 에 **남을 수 있다**. 프레임 경계는 호출자 소유이므로(§1) 호출자가 그 프레임을 통째로 폐기하고 다음 프레임을 이어 쓴다 — 수신 측은 전송 계층이 소유한 프레임 길이로 불완전한 프레임을 판별해 버린다. `Complete()` 는 멱등이고 `Dispose()` 는 **미커밋 꼬리만** 폐기한다.

sink 모드에서 프레임 버퍼 전용 표면(`WrittenSpan`·`Capacity`·`GetSpan`·`Advance`·`PatchInt32`·`ToArray`·`ToPooledBuffer`)은 `NotSupportedException` 이다. 조용한 빈 결과를 돌려주면 호출자가 데이터 유실을 놓치므로 즉시 실패한다.

### 3. 수신: 단일 세그먼트는 그 자리에서, 다중 세그먼트는 한 번만 선형화

`Deserialize<T>(ReadOnlySequence<byte>)` 는 `IsSingleSegment` 면 `First.Span` 을 그대로 읽고, 다중 세그먼트면 `ArrayPool` 로 정확히 한 번 선형화한 뒤 반환한다 — 호출자가 직접 모으는 것과 같은 비용이지만 풀링·반환을 라이브러리가 책임진다. 단일 세그먼트의 "선형화 없음"은 **코드 경로 속성**이다: 두 경로 모두 같은 바이트를 돌려주고 할당도 풀 기반이라 공개 관측 계약으로 고정하지 않는다(리뷰 F3).

### 4. 부분 읽기는 상태값으로 표현한다 (`DeserializeStatus`)

`TryDeserialize<T>(seq, frameLength, out T, out long bytesNeeded)` 와 `MessageStreamReader.TryReadFrame<T>(frameLength, out T)` 는 데이터가 모자라면 **파싱을 시작하지 않고** `NeedMoreData` 와 부족 바이트 수를 돌려준다. 예외로 흐름 제어를 하지 않는다(정상 상태이지 오류가 아니다). 스트림 경로는 필요한 만큼만 `Read` 하고 도착분을 버퍼에 보존하므로, 반복 호출이 같은 바이트를 다시 읽지 않는다.

프레임이 **손상**된 경우는 종전 분류를 유지한다 — 빈 입력 `ArgumentException`, 잘린 바이트(프레임 길이를 안다고 주장했는데 스트림이 먼저 EOF) `EndOfStreamException`, 헤더/와이어 불법 `InvalidDataException`, NonId 잔여 바이트 `InvalidDataException`. `NeedMoreData` 는 "아직"이고 나머지는 "틀렸다"다.

### 5. 생성기는 기존 캐시 경로를 재사용해 두 경로를 모두 방출한다

모든 메시지에 `Serialize(T, IBufferWriter<byte>)` 와 `Deserialize(ReadOnlySequence<byte>)` 오버로드를 추가 방출한다. 본문은 기존 `SerializerCache<T>.Serialize`/`Deserialize` 델리게이트를 그대로 호출하므로 방출기 코드 중복이 없고, 와이어를 만드는 코드는 여전히 한 곳(멤버 방출기)이다. 파생 타입이 기반의 `Deserialize(ReadOnlySequence<byte>)` 를 숨기므로 `new` 를 붙이고, `Serialize` 는 시그니처가 달라 `new` 를 붙이지 않는다(CS0108/CS0109).

### 6. 비동기·`PipeWriter` 는 이번 범위 밖

동기 진입점만 추가한다. 비동기 API 는 반환 타입(`ValueTask` 계열)과 취소·타임아웃 계약을 새로 정해야 하고, 그 결정은 전송 계층(DS_Communication)의 비동기 표면과 함께 설계해야 한다. 문서에 명시적으로 범위 밖으로 적었다.

## Alternatives considered

- **프레임 길이 접두사 도입** — 수신이 스스로 프레임을 자를 수 있어 가장 편하다. 기각: 모든 기존 프레임의 바이트가 바뀌고(ADR-0004 와이어 동결), NonId 길이 계약을 두 곳(접두사·실제 길이)에서 관리해야 한다. 전송 계층이 이미 프레이밍을 소유한다.
- **`Stream` 진입점을 `Deserialize(Stream)` 로 명명** — `Deserialize<AllTypesMessage>(null!)` 같은 기존 호출이 `byte[]` 오버로드와 모호해져(CS0121) 소스 호환성이 깨졌다. 기각하고 `DeserializeFromStream` 으로 분리했다.
- **`NeedMoreData` 를 예외로** — 흐름 제어에 예외를 쓰면 매 부분 수신마다 스택·예외 객체 비용이 붙고, 호출자가 정상 상태를 `catch` 로 처리해야 한다. 기각.
- **`MessageStreamReader` 대신 호출자 버퍼 요구** — 호출자가 매번 프레임 버퍼를 관리하고 부분 도착분을 보존해야 한다. 기각(풀링 버퍼 리더 하나로 대체).

## Consequences

- 공개 표면이 6개 늘었다: `Serialize(T|object, IBufferWriter<byte>)`, `MessageBufferWriter.Create(IBufferWriter<byte>, …)`·`IsStreaming`·`Complete()`, `Deserialize<T|object>(ReadOnlySequence<byte>)`, `TryDeserialize`(+`DeserializeStatus`), `DeserializeFromStream`(4개), `MessageStreamReader`.
- 1MB 페이로드 실측(풀 더운 상태): 원자적 경로 **0바이트**(미리 확보한 sink 기준), `byte[]` 경로 1,048,816바이트, 기본 크기 sink 는 목적지 자체 성장분 4,194,384바이트. 측정은 `StreamingSerializationTests` 가 `GC.GetAllocatedBytesForCurrentThread()` 로 고정한다. 원자적 경로는 목적지로의 복사가 정확히 1회다(스크래치 경유).
- `TryDeserialize` 는 `frameLength` 가 상한(`2146435071`)을 넘으면 `ArgumentOutOfRangeException` 을 던진다 — `bytesNeeded` 는 항상 상한 안의 값이다(리뷰 F2). `MessageStreamReader` 는 닫힌 스트림(EOF)도 `NeedMoreData` 로 보고한다: EOF 와 지연을 구별하지 못하므로 전송 계층의 종료 신호가 판별 수단이다(리뷰 F4).
- sink 모드는 `PatchInt32` 를 지원하지 않는다 — 길이 되돌림 패치는 프레임 버퍼가 있어야 하고, 스트리밍에서는 프레임 길이를 호출자가 이미 안다. 길이 예약이 필요한 호출자는 기존 `byte[]` 경로를 쓴다.
- `Dispose()` 후 `Complete()` 는 커밋할 것이 없다(no-op), `Complete()` 후 쓰기는 `InvalidOperationException`.
- 와이어·카탈로그·지문·기존 진입점 분류는 불변. 회귀 0(총 532, net8.0·net9.0 각각)이고, F03 스트리밍 계약 25건이 원자성·저수준 부분 프레임·상한 초과를 포함해 고정한다.

## 버전 정책

3.6.0 (minor) — 순수 추가형. 기존 시그니처·동작·바이트 불변, 마이그레이션 불필요.

## 검증

`Test/MessageProtocol.Tests/StreamingSerializationTests.cs` 25건 — 원자적 송신 실패 시 sink 0바이트(generic/object/생성 오버로드 3경로, 4KB 청크 경계를 넘긴 뒤 strict UTF-8 실패), 저수준 sink writer 가 부분 프레임을 남기고 호출자가 경계에서 폐기한 뒤 다음 프레임이 정상 파싱됨, sink/byte[] 바이트 동일, 1MB 할당 0, `frameLength` 상한 초과 `ArgumentOutOfRangeException`, 단일·다중 세그먼트 시퀀스, 세그먼트 경계 프레임, `NeedMoreData`(시퀀스·스트림·리더)와 부분 도착분 보존, `frameLength` 불일치 `InvalidOperationException`, 스트림 EOF `EndOfStreamException`, NonId 잔여·손상 `InvalidDataException`, sink 모드 `NotSupportedException` 7종, `Complete` 후 쓰기, 생성기 방출 오버로드(문자열 골든) 및 그 오버로드의 실제 왕복. 되돌림 프로브(실측): 원자적 송신을 sink 모드(`Create(bufferWriter)`+`Complete`)로 되돌리면 `Streaming_serialize_leaves_the_sink_untouched_when_serialization_fails` 가 실패한다. 기존 507건 회귀 0(총 532, net8.0·net9.0 각각).
