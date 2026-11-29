# MP L Wave 2 — MP-F10 다중 프로토콜 레지스트리 보고서

- 브랜치: `feature/l2` (from `main` @ v3.4.0, `c0b0778`)
- 버전: **3.5.0 (minor, 추가형)** — `Source/Directory.Build.props`
- 결정 기록: [`Document/05-Decisions/ADR-0013-multi-protocol-scopes.md`](../../../Document/05-Decisions/ADR-0013-multi-protocol-scopes.md)
- 커밋 접두: `feat(MP)-F10:`

## 1. 목표와 달성 상태

| 요구 | 상태 | 근거 |
| ---- | ---- | ---- |
| 프로토콜 식별자 + 스코프별 등록·조회 공개 | 완료 | `MessageProtocolId`, `ProtocolScope.Default`/`For(…)`, `scope.Register*`/`Serialize*`/`Deserialize*`/`Contains`/`TryGetRegisteredType` |
| 기본 스코프 100% 동일(바이트·지문·API) | 완료 | `MessageSerializer.*` → `ProtocolScope.Default` 위임, 시그니처·doc 보존. 기존 482건 회귀 0 |
| 같은 MessageId, 스코프별 다른 타입 | 완료 | 런타임 방출 어셈블리 alpha/beta 동일 wire id `0x207EA610` → 각자 타입 |
| 교차 스코프 명시 거부(진단 코드) | 완료 | `ProtocolScopeMismatchException` + `MSGPROT102`, 타입 소유 충돌은 `MSGPROT101` |
| 카탈로그 스코프 노출 + 골든 호환 | 완료 | `Snapshot(scope)`/`Verify(expected, scope)`/`ProtocolIds()`, `MessageContract` 6필드·직렬화 형식 불변 → 골든 무변경 |
| 생성기 스코프별 지문/등록 코드, 기존 산출물 바이트 불변 | 완료 | `[assembly: MessageProtocolScope("id")]` → `ProtocolScope.For("id").Register…` 인라인, 미지정 시 종전 문자열 그대로. 지문은 스코프 무관 |
| ADR + (필요 시) 마이그레이션 | ADR만 | 3.5.0 추가형 판정 → 마이그레이션 불필요(ADR §버전 정책) |
| 테스트 4종 + 되돌림 프로브 | 완료 | `ProtocolScopeTests` 9건 (§4) |

## 2. 공개 표면 (3.5.0 신규)

```csharp
public sealed class MessageProtocolId : IEquatable<MessageProtocolId>   // 값 동등성, Default = "default"
public sealed class ProtocolScopeMismatchException : KeyNotFoundException // DiagnosticCode = MSGPROT101 | MSGPROT102
[AttributeUsage(AttributeTargets.Assembly)] public sealed class MessageProtocolScopeAttribute

public sealed class ProtocolScope                     // 등록·디스패치 테이블 7개 소유
{
    public static ProtocolScope Default { get; }
    public static ProtocolScope For(MessageProtocolId id);
    public static ProtocolScope For(string id);
    public MessageProtocolId ProtocolId { get; }
    // 등록: RegisterHasIdMessage<T>(...) / <T>() / RegisterNonIdMessage<T>(...) / <T>() /
    //       RegisterGenericConstruction<T>(classId) / RegisterType(Type)
    // 디스패치: Serialize(object) / SerializePooled(object) / SerializeToWriter(object, ref ...) /
    //           Deserialize(byte[]|Span|Memory) / DeserializeExact(...) / DeserializeFromReader(ref ...)
    // 조회: Contains(uint) / TryGetRegisteredType(uint, out Type) / RegisteredMessageIdCount / GetGenericClassId<T>()
}

// MessageCatalog 추가
IReadOnlyList<MessageContract> Snapshot(ProtocolScope scope);
IReadOnlyList<string> Verify(IEnumerable<MessageContract> expected, ProtocolScope scope);
IReadOnlyList<MessageProtocolId> ProtocolIds();
```

`MessageSerializer` 의 공개 멤버는 **시그니처·동작 불변**이며 내부 구현만 `ProtocolScope.Default` 전달로 바뀌었다. 제네릭 핫 패스(`Serialize<T>`/`Deserialize<T>`)는 종전대로 `SerializerCache<T>` 만 읽는다 — 스코프 도입으로 추가되는 비용은 0이다.

## 3. 설계 요약

1. **테이블 소유 이동** — 등록 타입·id→타입·ClassId·writer·reader·제네릭 reader·제네릭 id 7개 표를 `ProtocolScope` 인스턴스로 옮겼다. static 표를 복제하지 않았으므로 "두 벌 구현"이 존재하지 않는다.
2. **타입 소유권** — 전역 `Type → ProtocolScope` 맵. 등록은 claim-first(기존 KI-38 규약 유지), 다른 스코프가 소유한 타입은 `MSGPROT101` 로 거부하고 발행 전면 되돌림. 같은 스코프 경쟁에서 진 쪽은 클레임을 해제하지 않는다(승자의 소유를 지우지 않기 위해).
3. **교차 스코프 프레임** — 와이어에 프로토콜 태그가 없다(와이어 포맷 불변). 디스패치 키가 없고 **같은 wire id 를 가진 유일한 다른 스코프**가 있으면 `MSGPROT102` 로 거부하고 두 프로토콜 이름을 메시지에 적는다. 후보가 0개 또는 2개 이상이면 종전 `KeyNotFoundException` 텍스트 그대로(모호한 추정 금지).
4. **예외 타입 계약** — `ProtocolScopeMismatchException : KeyNotFoundException`. 기존 `catch (KeyNotFoundException)`·퍼지 하네스·미등록 진단 테스트가 파생 타입 추가로 깨지지 않는다.
5. **생성기** — 어셈블리 속성 값을 `CollectProtocolScopeId` 로 읽어 `ProtocolScope.For(<literal>)` 문자열을 **호출 지점에** 인라인한다. 모듈 이니셜라이저 간 실행 순서는 CLR 이 보장하지 않으므로 "스코프를 만드는 별도 이니셜라이저"에 의존하면 등록이 조용히 기본 스코프로 갈 수 있다(`EmitState.ProtocolScopeId` 주석). 속성이 없으면 방출 문자열은 종전과 완전히 동일하다.
6. **지문** — 스코프는 와이어에 없으므로 레이아웃 지문·`WireLayout` 은 스코프와 무관하게 같다(같은 타입을 두 스코프에 넣을 수 없으므로 실제로도 모순 없음).

## 4. 테스트 (`Test/MessageProtocol.Tests/ProtocolScopeTests.cs`, 9건)

| 테스트 | 검증 |
| ------ | ---- |
| `the_default_scope_is_the_historical_singleton` | `For("default")` == `Default`, `ProtocolIds` 정렬, 미등록 id 조회 |
| `the_same_message_id_resolves_to_each_scopes_own_type` | alpha/beta 동일 wire id `0x207EA610` → 각자 타입, 다른 스코프에는 그 id 가 없음 |
| `a_frame_from_another_scope_is_rejected_with_the_frame_diagnostic_code` | beta 프레임을 alpha 로 디코드 → `MSGPROT102` + 두 프로토콜 이름, `KeyNotFoundException` 파생 확인 |
| `registering_a_type_into_a_second_scope_is_rejected_and_changes_nothing` | `MSGPROT101`, 두 스코프 등록 상태 불변 |
| `a_failed_registration_releases_the_type_claim_so_the_retry_succeeds` | 실패 후 클레임 되돌림 → 다른 스코프 재등록 성공(=되돌림 프로브) |
| `the_catalog_answers_per_scope_and_the_default_catalog_is_unchanged` | 스코프별 카탈로그 2행, 기본 카탈로그에 누출 없음 |
| `a_scoped_assembly_registers_into_its_scope_and_leaves_the_default_output_byte_identical` | 방출문이 `ProtocolScope.For("probe-alpha").Register…` / 무속성 어셈블리는 `MessageSerializer.Register…` |
| `the_layout_fingerprint_does_not_depend_on_the_scope` | 동일 소스의 스코프/비스코프 지문 동일 |
| `an_invalid_protocol_scope_id_is_a_build_error_instead_of_a_load_time_crash` | `MSGPROT024` 1건, 생성 코드는 기본 스코프 폴백 |

테스트는 새 csproj 없이 `GeneratorDriver` 로 프로토콜 어셈블리를 **런타임 방출**해 `Assembly.Load` + `RegisterAssembly` 로 실제 모듈 초기화를 돌린다(솔루션 파일 무변경, 스코프별 어셈블리 2개 필요 충족).

## 5. 게이트

| 게이트 | 명령 | 결과 |
| ------ | ---- | ---- |
| 빌드 | `dotnet build MessageProtocol.sln -c Release` | 경고 **0** / 오류 **0** |
| 테스트 net8.0 | `dotnet test Test/MessageProtocol.Tests/MessageProtocol.Tests.csproj -c Release --no-build -f net8.0` | 실패 **0**, 통과 **491**, 건너뜀 **0** |
| 테스트 net9.0 | 동일 `-f net9.0` | 실패 **0**, 통과 **491**, 건너뜀 **0** |
| 골든 카탈로그 | `Contracts/MessageCatalogTests` 포함 전체 실행 | 무변경(추가 행 없음) — `Contracts/message-catalog.json` diff 없음 |
| `git status` | 커밋 후 | clean |

기존 482건은 전부 그대로 통과하고 새 9건만 더해졌다(482 + 9 = 491).

## 6. 버전 판정 (3.5.0)

- 기본 스코프의 프레임 바이트·레이아웃 지문·카탈로그 골든·공개 API 가 모두 그대로다.
- 스코프는 옵트인(어셈블리 속성 한 줄)이며, 속성이 없으면 생성 산출물이 문자 단위로 동일하다.
- 기존 예외 계약(`KeyNotFoundException`)도 파생 타입 추가로 유지된다.
- **파괴적 요소 없음 → 4.0.0 아님, 마이그레이션 문서 불필요**(ADR-0013 §버전 정책에 근거 기록).

## 7. 문서 동기화

- `Document/05-Decisions/ADR-0013-multi-protocol-scopes.md` (신규, Accepted)
- `Document/02-Architecture/Feature-Spec.md` — F16 추가
- `Document/03-Reference/Public-API.md` — "다중 프로토콜 스코프 (MP-F10 · 3.5.0)" 절, 진단 계약에 `MSGPROT024`
- `Document/_meta/Changelog.md` — 2026-11-30 (10) 항목
- `Document/00-AI/CONTEXT.md` — 패키지 요약 3.5.0, Feature-Spec 범위 F1–F16
- `README.md` — "Multiple protocols in one process" 절, `skills/messageprotocol/SKILL.md` — 동일 절 + `MSGPROT024` 행 + 런타임 예외 표 갱신(공개 API 변경 트리거 충족, ADR-0009)
- `Source/MessageProtocol.CodeGenerator/AnalyzerReleases.Unshipped.md` — `MSGPROT022/023/024` 행(022·023 은 코드에만 있던 누락)

## 8. 알려진 한계 / 의도적 제외

- **와이어에 프로토콜 태그 없음** — 수신 측이 스코프를 정한다. "이 프레임이 어느 프로토콜인지" 를 바이트만으로 판별하는 기능은 요구에 없고 와이어 불변 조건과 충돌한다(ADR-0013 대안 §와이어 태그).
- **스코프 삭제·이름 변경 API 없음** — 등록은 프로세스 수명 동안 유지된다(기존 static 레지스트리와 동일한 계약).
- **이름 있는 스코프의 지연 자동 등록 없음** — 기본 스코프의 object 경로만 종전 `RegisterType` 복구를 유지한다. 이름 있는 스코프에 미등록 타입을 넣으면 `MSGPROT101` 또는 안내 예외다(임의 스코프로 등록을 옮기지 않는다는 의도적 결정).
- **정적 분석 캐시 주의** — 작업 중 편집 전 상태로 계산된 pi-lens/세션 캐시에 `MessageSerializeCodeEmitter.Method.cs` CS1513 등 오탐이 남아 있었다. 확인 결과 해당 파일은 중괄호 269/269·괄호 312/312 로 균형이고 `MessageProtocol.CodeGenerator` 프로젝트와 솔루션 전체가 오류 0 으로 빌드된다(캐시 오탐, 코드 결함 아님).

## 9. 되돌림 절차

`feature/l2` 를 버리면 3.4.0 상태로 완전히 돌아간다. 부분 되돌림이 필요하면 (a) `MessageSerializer` 위임을 다시 static 표로 인라인, (b) `ProtocolScope`·`MessageProtocolId`·어트리뷰트·예외 삭제, (c) 생성기의 `EmitState.ProtocolScopeId`/`CollectProtocolScopeId` 제거, (d) `MSGPROT024`·AnalyzerReleases 행 제거. 기존 메시지 산출물·골든·바이트는 어느 단계에서도 영향받지 않는다.
