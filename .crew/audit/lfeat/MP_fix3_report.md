# MP L Wave 3 — 리뷰 F1~F6 수정 보고서

브랜치 `feature/l3`, 리뷰 원본 `.crew/reviews/lwave3-MP.md`. 좌표사 결정은 **문서를 약화시키지 않고 코드를 계약에 맞추는 것**이었다. 와이어·골든·기존 `byte[]` 경로 바이트는 불변.

## 1. F1 (BLOCK) — sink 부분 프레임

### 원인

`MessageSerializer.Serialize(…, IBufferWriter<byte>)` 는 `MessageBufferWriter.Create(bufferWriter)` 로 sink 모드 writer 를 만들어 직접 직렬화했다. sink 모드는 `GetSinkChunk` 가 청크를 받을 때마다 `FlushSinkSpan()`(`Source/MessageProtocol.Core/Serialize/MessageBufferWriter.cs:151-159`)으로 **이미 쓴 청크를 `Advance` 로 커밋**한다. `Dispose()` 는 `_sinkSpan`/`_sinkOffset`(미커밋 꼬리)만 버리므로, 4KB 청크를 넘긴 뒤 실패하면 앞부분은 호출자 sink 에 남는다. 공개 XML 주석의 "실패 시 아무것도 남지 않는다"는 그래서 거짓이었다.

리뷰 실측(실패 유발: lone surrogate, 중첩 깊이 초과):

| sink | 남은 바이트 / 프레임 |
| ---- | ---- |
| `PipeWriter` | 8 / 20,013 |
| 기본 `ArrayBufferWriter<byte>` | 8 / 5,013 |
| 2000개 문자열 `List` | 24,409 / 26,013 (94%) |
| `TightWriter`(청크 = 요청 크기) | 9,008 / 9,013 |

이름만 걸려 있던 테스트 `Streaming_writer_discards_the_uncommitted_tail_when_disposed_without_complete` 는 `WriteInt32(1234)` **4바이트만** 써서 첫 4,096바이트 청크에 머물렀다 — 커밋이 일어나지 않으니 늘 통과했다.

### 수정 (`Source/MessageProtocol.Core/Serialize/MessageSerializer.Serialize.Sink.cs`)

세 송신 오버로드(generic·`object`·스코프 인지 `object`)가 모두 **원자적**이 되었다:

```csharp
var writer = MessageBufferWriter.Create();   // ArrayPool 스크래치
try
{
    serialize!(message, ref writer);
    bufferWriter.Write(writer.WrittenReadOnlySpan);   // 성공했을 때만, 정확히 1회
}
finally { writer.Dispose(); }
```

- 실패하면 `Write` 에 도달하지 않으므로 sink 에 **아무 바이트도 남지 않는다**.
- 비용: 풀 rent/return + sink 로의 복사 1회. 청크 단위 `Advance` 왕복이 사라져 sink 쪽 호출 수도 줄었다.
- 저수준 `MessageBufferWriter.Create(IBufferWriter<byte>)` 는 그대로 남기고 **계약을 명시**했다(클래스 요약·`Create`·`Dispose` XML): 청크가 차는 대로 커밋하므로 부분 프레임이 남을 수 있고, 프레임 경계는 호출자 소유이므로 호출자가 그 프레임을 폐기하고 다음 프레임을 이어 쓴다.

### 할당 실측

풀 더운 상태, 1MiB payload, 프레임 1,048,792바이트. `GC.GetAllocatedBytesForCurrentThread()` 차분(임시 프로브 계측 후 제거, 같은 계측을 `Streaming_serialize_allocates_no_frame_buffer_for_a_one_megabyte_payload` 가 상시 고정):

| 경로 | 할당 |
| ---- | ---- |
| 원자적 송신 → 미리 확보한 `ArrayBufferWriter<byte>(1MB + 4096)` | **0 B** |
| 원자적 송신 → 기본 크기 `ArrayBufferWriter<byte>()` | 4,194,384 B (목적지 버퍼 자체 성장, 라이브러리 할당 아님) |
| `SerializePooled`(기존 `byte[]` 경로) | 1,048,816 B |

프레임 바이트는 세 경우 동일하다. `ArrayPool<byte>.Shared` rent 실측(net8.0): 1MiB 요청은 정확히 1MiB 버퍼를, 1MiB+16 요청은 2MiB 버퍼를 반환하고 4회 예열 후 추가 할당은 0 — 스크래치가 커져도 정상상태 할당은 0이다.

### 테스트 교체

- **삭제**: `Streaming_writer_discards_the_uncommitted_tail_when_disposed_without_complete` (4바이트, 탐지력 0).
- **추가**: `Streaming_serialize_leaves_the_sink_untouched_when_serialization_fails` — 5KB `byte[]` + 2000개 문자열(마지막이 lone surrogate `"\uD800"`)로 **청크 경계를 넘긴 뒤** strict UTF-8 실패를 유발하고, generic·`(object)`·생성 오버로드 3경로에서 `Assert.Equal(0, sink.WrittenCount)` 를 단정한다.
- **추가**: `Streaming_writer_commits_a_partial_frame_that_the_caller_discards_at_the_boundary` — 저수준 경로가 부분 프레임을 남기는 것을 **사실로 고정**하고, 호출자가 경계에서 폐기한 뒤 다음 프레임이 정상 파싱됨을 확인한다(테스트 로컬 `DiscardableSink : IBufferWriter<byte>`).

### 되돌림 프로브 (실측)

`Serialize.Sink.cs` 를 종전 형태(`Create(bufferWriter)` + `writer.Complete()`)로 되돌리면 `Streaming_serialize_leaves_the_sink_untouched_when_serialization_fails` 가 **실패**한다(1 실패 / 0 통과, net8.0). 원자적 구현 복원 후 통과.

## 2. F2 (MEDIUM) — `TryDeserialize` 프레임 길이 상한

`Source/MessageProtocol.Core/Serialize/MessageSerializer.Deserialize.Streaming.cs:81`·`:102` 에 `frameLength > MaxFrameBytes` → `ArgumentOutOfRangeException` 을 추가했다. 종전에는 `int.MaxValue` 를 받아 `bytesNeeded` 2,147,483,634 를 돌려주며 2GB 대기를 요구했다 — `DeserializeFromStream`(`:133`·`:147`)과 `MessageStreamReader` 가 이미 거부하던 값을 시퀀스 경로만 통과시키고 있었다. XML 주석에 상한과 "`bytesNeeded` 는 항상 상한 안" 을 명시했다.

테스트: `TryDeserialize_rejects_a_frame_length_above_the_maximum_frame_size` (generic·object 두 오버로드).

## 3. F3 (LOW) — 단일 세그먼트 무복사 주장

할당으로 구별할 수 없는 **코드 경로 속성**임을 문서에 명시했다(`Public-API`·`Feature-Spec` F17·ADR-0014 §3·README·SKILL). 테스트 이름도 `ReadOnlySequence_deserialize_reads_a_single_segment_frame` 으로 바꾸고 주석으로 이유를 남겼다. 관측 계약으로 승격하지 않는다.

## 4. F4 (LOW) — EOF 와 NeedMoreData

`MessageStreamReader` 는 닫힌 스트림(0바이트 읽기)도 `NeedMoreData` 로 보고한다. 상태 enum 을 늘리는 대신 **한계를 문서화**했다(`MessageStreamReader` 클래스 요약·`TryReadFrame` XML, `Public-API`, ADR-0014 Consequences): EOF 와 지연을 구별하지 못하므로 종료는 전송 계층 신호가 판별한다.

## 5. F6 (NIT) — 송신 표면 두 개

정규 경로는 `MessageSerializer.Serialize(…, IBufferWriter<byte>)`(원자적)이고, `MessageBufferWriter.Create(sink)` 는 **저수준 조립 경로 — 실패 시 sink 소유권이 호출자에게 남는다**로 문서화했다. `ProtocolScope` 에는 sink 오버로드가 없음을 한 줄로 명시(스코프 위임은 `SerializePooled`/`SerializeToWriter` 뿐).

## 6. F5 (LOW) — 수치·문구 정정

| 지적 | 처리 |
| ---- | ---- |
| 1MB "0바이트" 무조건 서술 | 조건 명시: 풀 더운 상태 + sink 용량 확보. 미확보 시 4,194,384B 는 목적지 성장분. 반영: ADR-0014 Consequences, `Public-API`, `Feature-Spec` F17, README, SKILL, Changelog, 옛 보고서 §1·§2 |
| 옛 보고서 "그 외 16종" | **17종**으로 정정 |
| 옛 보고서 §5 "스쿼글 5건 + 2" 구성 | **위치·메시지 테스트 7건 + 카탈로그 골든 1건**으로 정정(수정 지시 문장은 각 테스트 내부 단언) |
| ADR "기존 507건/총 530" vs Changelog | 양쪽 모두 **현재 532** 기준으로 통일(499 → +23 F03 → +8 F07 → +2 이번 라운드) |
| `Public-API` "doubleing"·"의험 대비" | `doubling`·"의존성 부담 대비" |
| `Feature-Spec` F18 "험억 대비"·"오버를드" | "의존성 부담 대비"·"오버로드" |
| `DeserializeFromStream(stream)` 잔여 프레임 소비 | `Public-API` 스트림 행에 명시(정확히 한 프레임 읽고 다음은 남긴다) |

옛 보고서(`MP_wave3_report.md`) 상단에 F1 정정 배너를 넣어 거짓 문면이 그대로 남지 않게 했다.

## 7. 게이트

| 게이트 | 결과 |
| ------ | ---- |
| `dotnet build <csproj> --no-incremental` (CodeGenerator·Core·MessageProtocol·Sandbox·Benchmarks·Tests 6개 각각) | 오류 **0** · 경고 **0** (6/6) |
| `dotnet test … -f net8.0` | 통과 **532** · 실패 **0** · 건너뜀 **0** |
| `dotnet test … -f net9.0` | 통과 **532** · 실패 **0** · 건너뜀 **0** |
| 기존 `byte[]` 와이어·골든 카탈로그 | 무변경 (`ByteArray_path_wire_bytes_are_unchanged`, `Contracts/message-catalog.json` 미변경) |
| 되돌림 프로브 | 원자성 제거 시 새 실패 테스트만 실패 |
| `git status` | clean(본 보고서 커밋 후) |

솔루션 한 번에 `--no-incremental` 을 돌리면 `CS0006`(분석기 dll 미생성)과 `MSB3061/MSB3026`(분석기 dll 잠금)이 재현된다. `BuildInParallel=false` 로도 남는 기존 순서 경합으로, **이번 변경과 무관**하다(옛 보고서 §6 에 같은 증상 기록). 그래서 6개 프로젝트를 의존 순서로 각각 `--no-incremental` 빌드해 0/0 을 측정했다.

## 8. 문서 동기화

`Public-API`(MessageSerializer 표·스트리밍 계약 절·할당 절), `Feature-Spec` F17·F18, ADR-0014(§2·§3·Consequences·검증), README 스트리밍 절, `skills/messageprotocol/SKILL.md`, `Changelog`(신규 (13) 항 + (12) 정정), 옛 Wave 3 보고서, 본 보고서.

## 9. 남은 한계

- 저수준 sink 모드는 여전히 비원자적이다(의도). 원자성이 필요한 호출자는 `MessageSerializer.Serialize(…, IBufferWriter<byte>)`.
- `MessageStreamReader` 는 EOF 를 별도 상태로 구분하지 않는다(문서화된 한계).
- `PipeWriter` 비동기 경로·취소는 여전히 범위 밖(전송 계층과 함께 정해야 한다).
- 리뷰 루프(`review-until-clean`)는 이번 워커 범위에서 실행하지 않았다 — 프로젝트 규칙상 사용자 허락이 필요하다.

## 10. 되돌림 절차

이번 라운드는 커밋 1건(`fix(MP)-review: …`)이다.

```sh
git revert --no-edit <fix 커밋 해시>   # 원자적 송신·상한·테스트·문서 전부 되돌림
```

되돌리면 새 테스트 2건과 상한 테스트 1건이 사라지고 종전 530건 기준선으로 돌아간다.
