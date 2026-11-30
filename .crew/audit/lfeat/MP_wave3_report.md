# MP L Wave 3 — MP-F03 스트림/무복사 · MP-F07 생성기 IDE 경험 보고서

> **정정 (2026-11-30, 리뷰 F1 대응 · `.crew/audit/lfeat/MP_fix3_report.md`)** — 이 보고서의 §2·§3 은 "sink 모드가 부분 프레임을 남기지 않는다"고 적었으나 **거짓이었다**: 청크가 차는 대로 `Advance` 하므로 4KB 를 넘긴 뒤 실패하면 앞부분이 sink 에 남고, 그 실패 모드를 잡는다고 이름 붙은 테스트는 4바이트만 써서 늘 통과했다(실측: PipeWriter 8/20013, 기본 `ArrayBufferWriter` 8/5013, 2000문자열 24409/26013). 공개 진입점 `Serialize(…, IBufferWriter<byte>)` 는 이후 **원자적**(스크래치 경유 1회 쓰기)으로 바뀌었고 저수준 sink 모드는 "부분 프레임을 호출자가 경계에서 폐기" 계약으로 문서화했다. 테스트 총계도 530 → **532** 로 정정한다.

브랜치 `feature/l3` (base `main` v3.5.0), 버전 **3.6.0**, 커밋 `14a66cf`(F03)·`2fc6fb8`(F07) + 본 보고서 커밋. 머지·태그 없음.

## 1. 목표와 달성 상태

| 요구 | 상태 | 근거 |
| ---- | ---- | ---- |
| `Serialize(IBufferWriter<byte>, T)` 추가 | 완료 | `MessageSerializer.Serialize.Sink.cs` — `Serialize<T>(T, IBufferWriter<byte>)`, `Serialize(object, IBufferWriter<byte>)`, 스코프 인지 내부 오버로드 |
| `Deserialize<T>(ReadOnlySequence<byte>)` / `Stream` 진입점 | 완료 | `MessageSerializer.Deserialize.Streaming.cs` — `ReadOnlySequence`(+object), `DeserializeFromStream`(+object, 4개), `MessageStreamReader` |
| 대용량 중간 배열 복사 제거 | 완료 | 원자적 송신이 `ArrayPool<byte>` 스크래치에 직렬화 후 완성 프레임을 `Write` 1회로 복사. 1MB 풀 더운 상태·sink 용량 확보 시 스레드 할당 증가 **0바이트** |
| 기존 `byte[]` 경로 바이트 불변 | 완료 | 기존 499 테스트 무변경 통과, sink/byte[] 프레임 바이트 동일 단언(신규) |
| 부분 읽기 명시적 결과(예외 아님) | 완료 | `DeserializeStatus.NeedMoreData` + `bytesNeeded`/`NeededBytes`. 파싱 미시작·도착분 보존 |
| 할당/복사 감소 수치 보고 | 완료 | §2 표 (1MB: 원자적 경로 0B vs byte[] 1,048,816B, 기본 sink 는 목적지 성장 4,194,384B) |
| 생성기가 두 경로 지원(중복 최소화) | 완료 | `MessageSerializeCodeEmitter.Method.cs` — 기존 `SerializerCache<T>` 델리게이트 호출 오버로드 2개 추가 방출 |
| 진단 코드 픽스 **또는** 위치·메시지 개선 | 완료(최소 경로) | `DiagnosticLocations` + MSGPROT001/002 메시지 개선 |
| Incremental generator 전환 검토 | 완료(전환 불필요) | 이미 `IIncrementalGenerator` + `ForAttributeWithMetadataName` — SDK/Roslyn 최소 버전 영향 없음 |
| IDE 회귀 방지(위치·메시지 골든) | 완료 | `GeneratorIdeExperienceTests` 8건(위치·메시지 테스트 7건 + 카탈로그 골든 1건) |
| 테스트 각 6건 이상 + 되돌림 프로브 | 초과 달성 | F03 25건, F07 8건, 프로브 3건(§3·§5) |
| 문서·버전·커밋 접두·보고 | 완료 | §7·§8 |

## 2. F03 — 공개 표면과 계약

| 표면 | 계약 |
| ---- | ---- |
| `Serialize<T>(T, IBufferWriter<byte>)` · `Serialize(object, IBufferWriter<byte>)` | **원자적**(2026-11-30 리뷰 F1 반영) — payload 를 `ArrayPool<byte>` 스크래치에 먼저 직렬화하고 성공 시 완성 프레임을 `Write` 1회로 복사. 실패하면 sink 에 아무 바이트도 남지 않는다 |
| `MessageBufferWriter.Create(IBufferWriter<byte>, int maxNestingDepth = 64)` · `IsStreaming` · `Complete()` | 수동 구현용 sink 모드 — 청크가 차는 대로 커밋하므로 **부분 프레임이 남을 수 있다**. 프레임 경계는 호출자 소유이므로 호출자가 그 프레임을 폐기하고 다음 프레임을 이어 쓴다. 프레임 버퍼 전용 표면(`WrittenSpan`·`Capacity`·`GetSpan`·`Advance`·`PatchInt32`·`ToArray`·`ToPooledBuffer`)은 `NotSupportedException`. `Complete()` 후 쓰기는 `InvalidOperationException` |
| `Deserialize<T>(ReadOnlySequence<byte>)` · `Deserialize(ReadOnlySequence<byte>)` | 단일 세그먼트 `First.Span` 무복사, 다중 세그먼트 `ArrayPool` 1회 선형화 후 반환 |
| `TryDeserialize<T>(seq, int frameLength, out T, out long bytesNeeded)` (+object) | `data.Length < frameLength` → `NeedMoreData`, **파싱 미시작**. 충분하면 정확히 `frameLength` 바이트만. `frameLength` 가 상한(`2146435071`) 초과·0 이하면 `ArgumentOutOfRangeException` |
| `DeserializeFromStream<T>(Stream[, int frameLength])` (+object) | `frameLength` 생략 시 EOF 까지. 정확히 그 바이트만 `Read`, 스트림 선종료는 `EndOfStreamException` |
| `MessageStreamReader(Stream, bool leaveOpen = false, int initialCapacity = 256)` | 풀링 버퍼 재사용. `TryReadFrame<T>` 가 부족하면 `NeedMoreData`(도착분 보존), 부분 읽기 중 길이 변경은 `InvalidOperationException`. **닫힌 스트림(EOF)도 `NeedMoreData`** — EOF 와 지연을 구별하지 않으므로 종료는 전송 계층이 알린다 |
| `DeserializeStatus` | `Success`/`NeedMoreData` |

핵심 결정(ADR-0014):

- **프레임 길이는 호출자 소유** — 와이어에 길이 접두사를 넣지 않았다(ADR-0004·ADR-0006 불변, NonId 길이 계약 유지). 스트림/시퀀스 진입점은 `frameLength` 를 인자로 요구한다.
- **실패 분류 불변** — 빈 입력 `ArgumentException`, 프레임 중간 EOF `EndOfStreamException`, 손상·헤더 불법·NonId 잔여 `InvalidDataException`. `NeedMoreData` 는 "아직".
- **이름 결정** — `Deserialize(Stream)` 은 `Deserialize<T>(null!)` 이 `byte[]` 오버로드와 모호(CS0121, 소스 호환성 파괴)라 `DeserializeFromStream` 으로 분리.
- **sink 모드는 패치 불가** — 길이 되돌림이 필요한 호출자는 기존 `byte[]` 경로.

할당·복사 측정(`StreamingSerializationTests`, `GC.GetAllocatedBytesForCurrentThread()` 차분, 풀 더운 상태):

| 페이로드 1MiB | 할당 | 프레임 바이트 |
| -------- | -------- | -------- |
| `SerializePooled` + 복사(기존 `byte[]` 경로) | 1,048,816 B | 기준 |
| 원자적 `Serialize(T, IBufferWriter<byte>)`, 미리 확보한 sink(`ArrayBufferWriter<byte>(1MB + 4096)`) | **0 B** | 동일 |
| 같은 경로, 기본 크기 `ArrayBufferWriter<byte>()` | 4,194,384 B(목적지 싱크의 자체 성장 — 라이브러리 할당 아님) | 동일 |

생성기 방출(모든 메시지, `MessageSerializeCodeEmitter.Method.cs`):

```csharp
public static void Serialize({T} message, global::System.Buffers.IBufferWriter<byte> bufferWriter)
    => MessageSerializer.Serialize<{T}>(message, bufferWriter);
public new static {T} Deserialize(global::System.Buffers.ReadOnlySequence<byte> data)
    => MessageSerializer.Deserialize<{T}>(data);
```

기존 `Serialize(T)`/`Serialize(T, ref writer)`/`Deserialize(byte[])`/`Deserialize(ref reader)` 방출문은 바이트 단위로 불변.

## 3. F03 테스트·프로브

`Test/MessageProtocol.Tests/StreamingSerializationTests.cs` 25건: 원자적 송신 실패 시 sink 0바이트(generic·object·생성 오버로드 3경로, 4KB 청크 경계를 넘긴 뒤 strict UTF-8 실패), 저수준 sink writer 가 부분 프레임을 남기고 호출자가 경계에서 폐기한 뒤 다음 프레임 정상 파싱, sink/byte[] 바이트 동일, 1MB 할당 0, `frameLength` 상한 초과 `ArgumentOutOfRangeException`, 단일·다중 세그먼트·세그먼트 경계 프레임, `NeedMoreData` 3경로(시퀀스·스트림·`MessageStreamReader`)와 부분 도착분 보존, `frameLength` 불일치 `InvalidOperationException`, 스트림 EOF `EndOfStreamException`, NonId 잔여·잘린 프레임 `InvalidDataException`, sink 모드 `NotSupportedException` 7종, `Complete` 후 쓰기, 생성기 방출 골든 + 방출 오버로드 실제 왕복, object·스코프 경로.

되돌림 프로브(실측): 원자적 송신을 저수준 sink 모드(`Create(bufferWriter)` + `Complete()`)로 되돌리면 `Streaming_serialize_leaves_the_sink_untouched_when_serialization_fails` 가 실패한다.

## 4. F07 — 진단 위치·메시지

| 진단 | 종전 위치 | 3.6.0 위치 |
| ---- | ---- | ---- |
| MSGPROT001 | 타입 식별자(유지) | 타입 식별자 + 메시지에 "add the 'partial' modifier" |
| MSGPROT002 | **메시지 타입** 위치 | **partial 이 아닌 컨테이닝 타입** 위치 + 메시지에 컨테이닝 타입 이름 |
| MSGPROT005 | 타입 위치 | `[Message]` 의 `id` 생성자 인자(`id: 16777216` 이름 인자 포함), 폴백 타입 |
| MSGPROT013 | 타입 위치 | `category` 생성자 인자, 폴백 타입 |
| MSGPROT018 | 타입 위치 | `[Message]` 속성 사용부, 폴백 타입 |
| 그 외 17종 | 불변 | 불변(ID·위치·심각도·메시지) |

- 신규 `Source/MessageProtocol.CodeGenerator/DiagnosticLocations.cs` — 생성자 인자 대응은 `ConstructorArguments[i] ≡ Parameters[i]` 로 찾고 인자 이름은 `NameEquals`(=`name = value`, 필드/속성)와 **`NameColon`**(=`name: value`, 생성자 매개변수) 둘 다 본다. 이름 인자가 하나라도 있으면 위치 매핑은 쓰지 않는다. 모든 해석은 `context.CancellationToken` 을 관통한다.
- **CodeFixProvider 기각** — `Microsoft.CodeAnalysis.Workspaces.Common` 의존 + 분석기 패키지의 IDE 전용 어셈블리 배포가 Unity 6.0 LTS(Roslyn 4.3) 로드·배포 리스크 대비 이득이 작다. 위치·메시지 개선이 같은 사용자 목표(IDE 안에서 고칠 곳 인지)를 의존성 0으로 달성한다. 후속 후보로 문서에 남겼다.
- **Incremental generator** — `MessageCodeGenerator : IIncrementalGenerator`, `ForAttributeWithMetadataName` 2회 + `Collect().Combine()` + `RegisterSourceOutput`. 전환 작업 없음, 지원 SDK/Roslyn 최소 버전(`RoslynAnalyzerApiVersion` 4.3.0 / Unity 6.0) 불변.
- **카탈로그 수 정정** — `features.md`·Feature-Spec 이 "19종"이라 적었으나 실제는 **22종**(Shipped 16 + Unshipped 6, 007 은 Removed). 신규 골든 테스트가 두 릴리스 노트와 descriptor 표를 대조하므로 다음 신규 진단은 노트 없이는 통과하지 못한다.

## 5. F07 테스트·프로브

`Test/MessageProtocol.Tests/GeneratorIdeExperienceTests.cs` 8건 = **위치·메시지 테스트 7건**(`MSGPROT001`, `002`, `005` 위치 인자, `005` 이름 인자, `013`, `018`, `006` 멤버 회귀) + **카탈로그 골든 1건**. 수정 지시 문장 단언은 각 위치 테스트 안의 단언이며 별도 테스트가 아니다.

되돌림 프로브: 위치 계산을 종전 `typeSymbol.Locations.FirstOrDefault()` 로 되돌리면 위치·메시지 테스트 7건이 실패한다. descriptor 를 추가하고 `AnalyzerReleases.*` 에 올리지 않으면 카탈로그 테스트가 실패한다.

## 6. 게이트

| 게이트 | 결과 |
| ------ | ---- |
| `dotnet build MessageProtocol.sln -c Release --no-incremental` | 경고 **0** · 오류 **0** |
| `dotnet test Test/MessageProtocol.Tests/MessageProtocol.Tests.csproj` net8.0 | 통과 **532** · 실패 **0** · 건너뜀 **0** |
| 동일 net9.0 | 통과 **532** · 실패 **0** · 건너뜀 **0** |
| 골든 카탈로그(`Contracts/message-catalog.json`) | 무변경(스냅샷 재생성 불필요) |
| 기존 와이어 | 무변경 — 기존 499 테스트 그대로 통과 + sink/byte[] 바이트 동일 단언 |
| `git status` | clean(본 보고서 커밋 후) |

테스트 증가: 499 → **532** (+23 F03, +8 F07, +2 리뷰 F1 대응).

빌드 참고: 완전 클린 상태에서 `--no-incremental` 의 **첫 실행**은 `MessageProtocol.csproj` 가 `OutputItemType="Analyzer"` 인 CodeGenerator 출력을 먼저 요구해 `CS0006` 으로 실패할 수 있었다(두 번째 실행 0/0). 이는 이번 변경과 무관한 기존 빌드 순서 특성이며, 아래 되돌림 절차에서 같은 증상이 나오면 한 번 더 빌드하면 된다.

## 7. 버전 판정 — 3.6.0

순수 추가형. 공개 시그니처·기존 동작·와이어·카탈로그·지문 불변이므로 minor. `Source/Directory.Build.props` `3.5.0 → 3.6.0`.

## 8. 문서 동기화

- `Document/02-Architecture/Feature-Spec.md` — F17(F03)·F18(F07) 신규, "스트리밍 I/O" 행을 부분 구현으로 갱신.
- `Document/03-Reference/Public-API.md` — "스트리밍·시퀀스 입출력 (MP-F03 · 3.6.0)"·"생성기 진단 위치·메시지 (MP-F07 · 3.6.0)" 절, `MessageSerializer` 표 2행.
- `Document/05-Decisions/ADR-0014-streaming-entry-points.md` — 신규(프레임 길이 호출자 소유·sink 모드·NeedMoreData 상태·비동기 범위 밖).
- `Document/_meta/Changelog.md` — 2026-11-30 (12) 3.6.0 절.
- `README.md` — 3.6.0, "Streaming and zero-copy serialization (3.6.0)" 절.
- `skills/messageprotocol/SKILL.md` — 런타임 API 표 6행, 스트리밍 계약 문단, 진단 위치 문단.
- `Document/03-Reference/Packages.md` — 버전 3.6.0.

## 9. 알려진 한계 / 의도적 제외

- `PipeWriter`·비동기(`ReadAsync`/`WriteAsync`) 미지원 — 반환 타입·취소·타임아웃 계약을 전송 계층(DS_Communication)과 함께 정해야 한다.
- sink 모드는 `PatchInt32` 불가(프레임 버퍼 없음) — 길이 되돌림이 필요한 경로는 기존 `byte[]` 유지.
- 저수준 sink 모드는 원자적이지 않다 — 실패하면 커밋된 앞부분이 남는다. 원자성이 필요하면 `MessageSerializer.Serialize(…, IBufferWriter<byte>)` 를 쓴다.
- `MessageStreamReader` 는 EOF 와 데이터 지연을 구별하지 못한다(`NeedMoreData` 동일) — 전송 계층의 종료 신호가 판별 수단이다.
- `Deserialize<T>(ReadOnlySequence<byte>)` 는 시퀀스 전체를 한 프레임으로 간주한다(길이 인자 없음). 프레임 경계를 알면 `TryDeserialize(frameLength)` 를 쓴다.
- CodeFixProvider 미도입(§4 사유). 후속 후보.
- 리뷰 루프(`review-until-clean`)는 이번 워커 범위에서 실행하지 않았다 — 프로젝트 규칙상 사용자 허락이 필요하다.

## 10. 되돌림 절차

```sh
git revert --no-edit 2fc6fb8   # F07 진단 위치·메시지·골든
git revert --no-edit 14a66cf   # F03 스트리밍·sink·emitter·문서·버전
```

두 커밋은 독립적이다(F07 은 진단 표면만, F03 은 직렬화 표면만). F03 만 되돌리면 스트리밍 API·생성기 오버로드·ADR-0014·3.6.0 범프가 사라지고, F07 만 되돌리면 진단 위치·메시지·카탈로그 골든이 종전으로 돌아간다. 되돌린 뒤 `dotnet build` 1회 + `dotnet test` 로 499 기준선을 재확인한다.
