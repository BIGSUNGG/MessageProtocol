# MP L Wave 2 — 리뷰 BLOCK(N1~N6) 해소 보고서

- 브랜치: `feature/l2` (기준 `22b594e` — Wave 2 MP-F10 커밋)
- 리뷰: [`.crew/reviews/lwave2-MP.md`](../../reviews/lwave2-MP.md) — 판정 **BLOCK**, N1(필수) + N2~N6
- 커밋 접두: `fix(MP)-review:`
- 결정 기록: [ADR-0013](../../../Document/05-Decisions/ADR-0013-multi-protocol-scopes.md) 정정·보강 (새 ADR 없음 — 파괴적 변경 없음)
- 게이트: 빌드 경고 0·오류 0(의존 순서 프로젝트별 `-t:Rebuild`, 아래 §4), `MessageProtocol.Tests` **net8.0 499 통과 / net9.0 499 통과**, 실패 0·건너뜀 0, 골든 카탈로그 기존 행 무변경, `git status` clean

## 1. 처리 요약

| 항목 | 리뷰 지적 | 조치 | 근거 |
| ---- | -------- | ---- | ---- |
| **N1**(필수) | 스코프 어셈블리의 제네릭 메시지가 생성 코드에서 ClassId 를 **기본 스코프**에서 읽어 직렬화 즉사 + KI-5 대조 게이트 휴면 | 생성기 두 조회를 `{registrationTarget}.GetGenericClassId<…>()` 로 방출, `EmitState` 전달. 기본 스코프 방출문은 종전과 동일 | `MessageSerializeCodeEmitter.Method.cs:87,227`, `Define.cs:47,49` — §2 |
| N2 | ADR-0013 §6 이 존재하지 않는 `MessageCatalog.Snapshot(ProtocolProtocolId)` 오버로드를 문서화 | 허구 행 삭제, 실제 표면 5개만 남김 | `ADR-0013` §6 ↔ `MessageCatalog.cs:36,48,67,121,131` |
| N3 | ADR 의 "클레임 해제 제거 시 `MSGPROT101` 실패" 주장이 측정과 불일치(같은 스코프 재시도는 누수를 못 봄) | **다른 스코프**에서 재등록을 관측하는 테스트로 교체, ADR 문장을 실측으로 정정 | `ProtocolScopeTests.a_failed_registration_releases_the_type_claim_for_another_scope`, `ClaimTypeOwnership` |
| N4 | 미커버 분기 3개(다중 소유 id, 이름 있는 스코프 미등록 타입 안내, 스코프 위임 표면) | 테스트 4건 추가 — 계약은 넓히지 않고 실제 동작을 고정 | §3 N4 |
| N5 | "git status clean" 허위, README 잔재 주석, 버전 표기 3.2.1 잔존 | `.gitignore` 에 런타임 상태 추가, 주석·버전 정정 | `.gitignore`, `README.md:7,301`, `Packages.md:11,54` |
| N6 | 이름 있는 스코프의 미등록 안내가 기본 스코프 등록을 권고 | 안내가 **그 스코프**를 지목(생성기 안내문·`GetWriterInvoker` 둘 다). 기본 스코프 문면 불변 | `MessageSerializeCodeEmitter.Method.cs:88`, `MessageSerializer.Serialize.cs:190-197` |

## 2. N1 — 스코프 인식 ClassId 조회

### 결함 메커니즘

생성된 제네릭 메시지는 쓰기에서 ClassId 를 헤더 뒤 3바이트로 기록하고, 읽기에서 판독한 3바이트를 등록 ClassId 와 대조한다(KI-5). 두 조회가 `MessageSerializer.GetGenericClassId<T>()` = **기본 스코프**로 고정되어 있었다:

```csharp
// 수정 전 (스코프 어셈블리에서도 불변)
uint __classId = MessageSerializer.GetGenericClassId<Envelope<T>>();
uint __expectedClassId = MessageSerializer.GetGenericClassId<Envelope<T>>();
```

- `[assembly: MessageProtocolScope("billing")]` 어셈블리를 `ProtocolScope.For("billing").RegisterGenericConstruction<…>(1)` 로 정상 등록해도 생성 코드는 기본 스코프를 읽어 `__classId == 0` → `InvalidOperationException("This generic construction is not registered for serialization; …")` 로 **쓰기 즉사**.
- 읽기 기대값도 0 이라 대조가 `if (__expectedClassId != 0 && …)` 에서 통과 → 같은 선언의 다른 구성 프레임이 조용히 재해석 = KI-5 게이트의 **스코프 사각지대**.

### 수정

```csharp
// 수정 후 — state.ProtocolScopeId 유무로 대상만 바뀐다
string registrationTarget = RegistrationTarget(state.ProtocolScopeId);   // null → "MessageSerializer", "billing" → "ProtocolScope.For(\"billing\")"
uint __classId         = {registrationTarget}.GetGenericClassId<Envelope<T>>();
uint __expectedClassId = {registrationTarget}.GetGenericClassId<Envelope<T>>();
```

- `EmitSerialize`/`EmitDeserialize` 가 `EmitState state` 를 받고(`Define.cs:47,49`), `RegistrationTarget` 은 등록 코드가 이미 쓰던 헬퍼를 그대로 재사용한다 — 새 추상화 없음.
- **기본 스코프 방출문은 바이트 단위로 동일**하다(기존 진단 테스트 `GeneratorDiagnosticTests.cs:265` 가 `MessageSerializer.GetGenericClassId<Box<T>>()` 리터럴을 계속 요구하고 통과한다).
- 안내 문구도 같은 대상을 지목하도록 함께 고쳤다(§3 N6) — 기본 스코프를 지목하면 안내를 따른 소비자가 같은 예외를 다시 만난다.

### 고정한 테스트 (전부 신규, `Test/MessageProtocol.Tests/ProtocolScopeTests.cs`)

| 요구 | 테스트 | 고정 내용 |
| ---- | ------ | --------- |
| (a) 스코프 등록 → 왕복 성공 | `a_scoped_generic_construction_round_trips_through_its_scope` | `probe-generic` 어셈블리(`[assembly: MessageProtocolScope("probe-generic")]`, `[GenericMessage(..., ClassId=1/2)]`)에서 `ScopeProbeGeneric.ScopedEnvelope<int>` 를 직렬화 → 헤더 3바이트가 `00 00 01`, 역직렬화 값 17 일치. 둘째 구성은 `0x02` |
| (b) 같은 선언·다른 구성 → 거부 | `a_frame_of_another_construction_of_the_same_declaration_is_rejected` | `long` 구성 프레임을 `ScopedEnvelope<int>.Deserialize(byte[])` 로 읽으면 `TargetInvocationException` → `InvalidDataException` 에 `0x000002`·`0x000001`·선언 이름이 실린다 |
| (c) 기본 스코프 회귀 0 | 기존 491건 + `the_generated_generic_class_id_lookup_follows_the_assembly_scope` | 생성문이 스코프 어셈블리에서는 `ProtocolScope.For("probe-generic").GetGenericClassId<…>()`, 스코프 없는 어셈블리에서는 종전 리터럴이고 `ProtocolScope.For(` 를 포함하지 않는다 |

### 되돌림 프로브 (되돌린 뒤 해당 테스트만 실패하는 것을 실측)

| 되돌린 지점 | 결과 |
| ----------- | ---- |
| 두 조회를 `MessageSerializer.GetGenericClassId<…>()` 로 복구 | **실패 3 / 통과 14** — 위 (a)(b)(c) 세 테스트만 실패 |
| `registrationTarget` 세 곳을 모두 `"MessageSerializer"` 로 복구(등록·안내까지) | 실패 11 / 통과 6 (스코프 등록 전반이 무너짐 — 수정 범위 확인용) |

## 3. N2~N6 조치

### N2 — ADR-0013 §6 카탈로그 표 정정

`Snapshot(ProtocolProtocolId)` 오버로드는 존재하지 않는다. `MessageCatalog` 의 실제 공개 표면은 `Snapshot()`(`MessageCatalog.cs:36`), `Snapshot(ProtocolScope)`(`:48`), `ProtocolIds()`(`:67`), `Verify(IEnumerable<MessageContract>)`(`:121`), `Verify(expected, ProtocolScope)`(`:131`) 다섯 개뿐이라 표에서 허구 행을 삭제했다. 문서가 코드보다 넓던 전형적 사례라 §6 아래 문장도 "스코프는 행 키가 아니라 조회 인자" 로 유지했다.

### N3 — 클레임 해제가 실제로 관측되게

`ClaimTypeOwnership` 은 같은 스코프가 이미 소유하면 **성공**으로 처리하므로, 같은 스코프 재시도는 해제 누수를 볼 수 없다(리뷰 지적이 정확했다). 신규 테스트는 첫 스코프(`probe-release-first`)에서 NonId 플래그가 붙은 id 로 등록을 **검증 단계에서** 실패시키고, 곧바로 다른 스코프(`probe-release-second`)에서 같은 타입을 등록해 소유권·디코드가 성공하는지 본다. 되돌림 프로브: `RegisterHasIdMessage` catch 의 `ReleaseTypeOwnership(typeof(T), ownershipClaimed);` 를 지우면 이 테스트만 실패한다. ADR-0013 검증 절의 종전 문장(“해제하지 않으면 재시도 테스트가 `MSGPROT101` 로 실패”)은 사실이 아니므로 실측 결과로 교체했다.

### N4 — 미커버 분기 3개 고정 (계약 확장 없음)

1. **두 스코프가 함께 소유한 id** — `FindOnlyOtherScopeWithMessageId` 는 다른 소유자가 0명 또는 2명 이상이면 null 을 돌려주고, 그 결과 `KeyNotFoundException` 이다(추측 금지). `an_id_owned_by_two_other_scopes_is_unknown_rather_than_a_guess` 가 이를 고정한다. 되돌림 프로브: 가드를 첫 소유자 반환으로 넓히면(`if (other is null) other = candidate;`) 이 테스트만 실패.
2. **이름 있는 스코프의 미등록 타입 안내** — `an_unregistered_type_names_a_registration_call_on_the_scope_it_will_be_used_in` 이 `ProtocolScope.For("probe-generic").RegisterType` 문면을 요구한다(기본 스코프는 종전 지연 `RegisterType` 복구 경로라 안내 분기에 도달하지 않으므로 스코프에서만 성립).
3. **스코프 위임 표면** — `the_scope_delegated_entry_points_route_into_the_scope`(`SerializePooled`·`SerializeToWriter`·`DeserializeExact`·`DeserializeFromReader`), `the_reflection_registration_overloads_publish_into_their_own_scope`(`RegisterHasIdMessage<T>()`·`RegisterNonIdMessage<T>()`, NonId 는 타입 자체 `Deserialize(ref reader)` 로 판독).

### N5 — 위생

- `.gitignore`: `.crew/state/`, `.crew/audit/prune.jsonl` 추가(감사 보고서 `.crew/audit/**`·리뷰 `.crew/reviews/**` 는 계속 추적). 그 결과 `git status` 가 실제로 깨끗하다.
- `README.md:7` `- **Version:** 3.2.1` → `3.5.0`, 스코프 예제의 잔재 주석 `// Billing.InvoiceClosed (alpha's type)` → `// Billing.InvoiceClosed`.
- `Document/03-Reference/Packages.md:11,54` 의 3.2.1 표기 2곳 → 3.5.0.

### N6 — 안내 문구가 스코프를 지목

- 생성기: `"... or call ProtocolScope.For(\"billing\").RegisterGenericConstruction at startup."`(`MessageSerializeCodeEmitter.Method.cs:88`).
- 런타임: `MessageSerializer.Serialize.cs:190-197` 의 `registrationTarget` 이 기본 스코프면 `MessageSerializer`, 이름 있는 스코프면 `ProtocolScope.For("<id>")` 를 지목한다(종전 기본 스코프 문면 불변).
- 되돌림 프로브: 런타임 안내를 `MessageSerializer.RegisterType(...)` 로 복구하면 `an_unregistered_type_names_a_registration_call_on_the_scope_it_will_be_used_in` 만 실패.

## 4. 게이트

| 게이트 | 명령 | 결과 |
| ------ | ---- | ---- |
| 비증분 빌드(의존 순서) | `dotnet build <proj> -c Release -t:Rebuild` × CodeGenerator → Core → MessageProtocol → NetStandardFixtures → Tests → Benchmarks → Sandbox | **경고 0 · 오류 0** (7개 프로젝트 전부) |
| 솔루션 빌드 | `dotnet build MessageProtocol.sln -c Release` | 경고 0 · 오류 0 |
| 테스트 net8.0 | `dotnet test Test/MessageProtocol.Tests/MessageProtocol.Tests.csproj -c Release --no-build -f net8.0` | **499 통과 · 실패 0 · 건너뜀 0** |
| 테스트 net9.0 | 같은 명령 `-f net9.0` | **499 통과 · 실패 0 · 건너뜀 0** |
| 골든 카탈로그 | `Snapshot_Matches_Golden_Contract_File` 포함 전체 통과 | 기존 행 무변경(`Contracts/message-catalog.json` 미수정) |
| 워크트리 | `git status --porcelain` | clean |

**솔루션 수준 `--no-incremental` 은 CS0006 으로 실패한다 — 내 변경과 무관한 기존 도구 체인 경쟁이다.** 분석기 참조 DLL(`Source/MessageProtocol.CodeGenerator/bin/Release/netstandard2.0/MessageProtocol.CodeGenerator.dll`)을 Clean 이 먼저 지우고 소비자 `CSC` 가 그 뒤에 읽어서 생긴다. 무변경 커밋 `22b594e` 의 새 워크트리에서 같은 명령을 돌려 **동일 오류를 재현**했고, `Document/03-Reference/Packages.md:54` 에 이미 기록돼 있던 제약이다. 그래서 비증분 게이트는 그 문서가 지시하는 의존 순서 프로젝트별 `-t:Rebuild` 로 수행했다(7개 전부 0/0) — 하우스 규약대로이며, 이번에 재현 사실을 Packages.md 에 한 줄 덧붙였다.

## 5. 문서 동기화

- [ADR-0013](../../../Document/05-Decisions/ADR-0013-multi-protocol-scopes.md): §5 에 제네릭 ClassId 조회 규칙 추가, §6 허구 API 행 삭제, Consequences 에 **알려진 한계** 명시, 검증 절 재작성(17건·499·프로브 4건·N3 교훈).
- [Feature-Spec](../../../Document/02-Architecture/Feature-Spec.md) F16: "제네릭 ClassId" 행 추가, 검증 문단 17건/499 로 갱신.
- [Public-API](../../../Document/03-Reference/Public-API.md): `GetGenericClassId<T>()` 행(스코프 생성 코드는 그 스코프를 읽는다), 생성기 절(ClassId 조회·안내), 자동 등록 예외 절(안내가 스코프 지목).
- [Packages](../../../Document/03-Reference/Packages.md): 버전 3.5.0, CS0006 재현·비증분 게이트 절차.
- `README.md`: 스코프 절에 제네릭 ClassId·안내 bullet, 버전·주석 정정.
- `skills/messageprotocol/SKILL.md`: 스코프 표(생성 조회·안내), 보장 문단(클레임 해제는 다른 스코프에서 관측), 제네릭 구성 절.
- [_meta/Changelog](../../_meta/Changelog.md): `2026-11-30 (11)` 항목.

## 6. 남은 위험 / 후속 (이번 범위 밖, 미수정)

1. **`object`/타입 매개변수 `T` 멤버의 기본 스코프 디스패치** — `MessageSerializeCodeEmitter.Member.cs:442`(`MessageSerializer.SerializeToWriter`)·`:462`(`DeserializeFromReader`). 스코프 어셈블리의 메시지가 이런 멤버를 가지면 그 멤버만 기본 스코프에서 해석된다. 리뷰 N1~N6 에 없어 고치지 않았고 ADR-0013 Consequences 에 기록했다. 테스트로 약속하지 않는다. N1 과 같은 계열의 스코프-사각지대라 후속 라운드 후보.
2. **제네릭 선언의 카탈로그 행** — `MessageCatalog.Snapshot(scope)` 는 제네릭 선언을 **선언된 raw MessageId** 로 노출한다(구성은 지문 `constructions:` 로 드러남). 기본 스코프도 동일한 기존 동작이라 계약 변경(골든 행 변경 = 금지)을 피해 손대지 않았고, 그 결과 스코프 카탈로그의 id 집합에는 composited wire id 가 나타나지 않는다.
3. **솔루션 `-t:Rebuild` CS0006** — 위 §4. 코드 결함 아님, 도구 체인 제약.
