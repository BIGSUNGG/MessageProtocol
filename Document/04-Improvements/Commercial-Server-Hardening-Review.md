---
status: active
updated: 2026-11-10
tags: [review, hardening, commercial-readiness]
---

# Commercial Server Hardening Review (2026-11-10)

기준 커밋 `a9f343d`(3.2.1) → 마지막 Source/·Test/ 변경 커밋 `1c8f489`. 목적: **상용 Unity 게임 서버**(서버 = .NET 8/9, 클라이언트 = Unity · netstandard2.1 · IL2CPP, 불신 클라이언트가 보낸 바이트를 서버가 역직렬화)에서 써도 문제가 없는지 보안·속도·구조 3차원으로 전수 검토하고, 실사용 장애 시나리오의 테스트 공백을 메우는 것. 와이어 포맷·비호환 공개 API·의존성·버전은 불변 유지했다.

## 1. 영역 × 차원 최종 판정

검토자: `opencode-go/deepseek-v4.1-flash` reviewer 서브에이전트(review-until-clean 절차, review-structure/security/performance 기준). 각 칸의 근거 파일은 `artifacts/review/final-cumulative-1c8f489.md`(누적 diff `a9f343d..1c8f489` 최종 리뷰 — `VERDICT: CLEAN`, 스탬프 `REVIEW: APPROVE / MAJORS: 0`, 12칸 전부 CLEAN)이며, 1차 리비전(`d80a329`) 판정 원문은 `artifacts/review/final-cumulative-d80a329.md`. 영역별 선행 라운드 원문은 1차 감사 4건(`phase1-core.md`·`phase1-generator.md`·`phase1-generated.md`·`phase1-tests.md`)과 아래 §2 라운드 기록에 있다.

| 영역 | 구조 | 보안 | 속도 | 근거 파일 |
| --- | --- | --- | --- | --- |
| Core 런타임 | CLEAN | CLEAN | CLEAN | `artifacts/review/final-cumulative-1c8f489.md` |
| MessageProtocol(패키징) | CLEAN | CLEAN | CLEAN | `artifacts/review/final-cumulative-1c8f489.md` |
| CodeGenerator | CLEAN | CLEAN | CLEAN | `artifacts/review/final-cumulative-1c8f489.md` |
| 방출 생성 코드 | CLEAN | CLEAN | CLEAN | `artifacts/review/final-cumulative-1c8f489.md` |

게이트 영수증은 소스·테스트 리비전에 결속한다(`run-1c8f489.log`) — 이후 커밋은 문서·게이트 스크립트 전용이라 HEAD 해시가 문서 수정마다 변하므로, 영수증 대조는 항상 소스 리비전의 사본으로 한다.

검토 리비전: `1c8f489`(마지막 Source/·Test/ 변경 커밋). 누적 diff `a9f343d..1c8f489`, 44 files, +2660/−87. 최종 판정 원문: `artifacts/review/final-cumulative-1c8f489.md`(`VERDICT: CLEAN` / `REVIEW: APPROVE / MAJORS: 0`). 게이트 영수증: `artifacts/gates/run-1c8f489.log`(clean+build 단발, 재시도 0, test 379/379 ×2 TFM, Sandbox exit 0).

## 2. 라운드 기록

| 라운드 | 대상 | 판정 | 처리 |
| --- | --- | --- | --- |
| 1차 감사 4건 | Core·CodeGenerator·생성 코드·테스트/시나리오 전수 | ISSUES(반드시 8건 포함) | 수정 대상 확정 |
| 영역 A 1~3차 | Core + 패키징 | ISSUES(권장 4 → MAJOR 1) | 등록 시점 문구·예외 계약·문서 목록·frontmatter 교정 |
| 영역 B 1차 | CodeGenerator | ISSUES(MAJOR 1) | `MSGPROT020` 과잉 예약(`__` 전체 → 4개 접두)·arity·메모이제이션 교정 |
| 영역 B/C/D 최종 | 9칸 | B 구조 ISSUES(권장 3), C·D 6칸 CLEAN | ref-kind 판정 교정 + 주석 정합 |
| 최종 누적 1차 (`d80a329`) | 12칸 | ISSUES(12칸 CLEAN, MAJOR 0) — 영역 밖 권장 3건 | `.gitignore` 복귀, 테스트 수 정리, 하네스 진단 단언 |
| 최종 누적 2차 (`9a0c59a`) | 12칸 | **CLEAN** | AD0001 가드 반영 |
| 최종 누적 3차 (`1c8f489`) | 12칸 | **CLEAN, 12칸 전부 CLEAN, MAJOR 0** | `artifacts/review/final-cumulative-1c8f489.md`, 동일 리비전 게이트 `run-1c8f489.log` |

## 3. 이번에 고친 결함

| KI | 요지 | 회귀 테스트 |
| --- | --- | --- |
| KI-44 | `PooledBuffer` 사본을 서로 다른 스레드가 동시 Dispose 하면 같은 배열이 `ArrayPool` 에 두 번 반납(세션 간 데이터 혼입) | `PooledBufferCopyOwnershipTests.concurrent_dispose_of_copies_returns_to_pool_exactly_once` |
| KI-45 | 컬렉션 길이 접두사의 모든 음수를 null 로 복호(−2…`int.MinValue`) | `CollectionGuardTests.negative_length_prefix_below_minus_one_is_rejected_for_every_collection_shape`, `minus_one_length_prefix_still_decodes_as_null_for_every_collection_shape`, `NetStandardFallbackTests.negative_collection_length_prefix_is_rejected_on_fallback_path` |
| KI-46 | `ReadBoolean` 이 0 이 아닌 모든 바이트를 true 로 판독 | `BooleanStrictnessTests.reader_rejects_boolean_bytes_other_than_zero_and_one`, `reader_accepts_zero_and_one`, `boolean_field_bytes_other_than_zero_and_one_are_rejected` |
| KI-47 | **컬렉션을 거치는 구조체 재귀**가 깊이 가드를 우회 → 원격 스택 오버플로(원격 DoS) | `NestingDepthTests.recursive_struct_read_beyond_the_default_limit_is_rejected_with_invaliddataexception`, `recursive_struct_read_at_a_raised_limit_succeeds`, `recursive_struct_write_beyond_the_write_limit_is_rejected_with_invalidoperationexception`, `non_recursive_struct_payload_does_not_emit_depth_guards` |
| KI-48 | 가변 요소 선할당 가드가 요소 최소 1바이트 가정 → `decimal` 16배·고정 구조체 12배 증폭 | `CollectionGuardTests.decimal_collection_count_exceeding_remaining_bytes_throws_before_allocation`, `string_collection_count_exceeding_remaining_bytes_throws_before_allocation`, `struct_element_collection_count_exceeding_remaining_bytes_throws_before_allocation`, `well_formed_decimal_and_struct_collections_round_trip_after_guard_introduction` |
| KI-49 | 재그 배열 판독이 `new int[][len]` 방출 → CS1586+CS0178 컴파일 실패 | `GeneratorDiagnosticTests.jagged_array_member_generates_compilable_round_trip` |
| KI-50 | `CollectionsMarshal.SetCount`(.NET 8+)를 타입 존재만 보고 방출 → net6/7 소비자 CS0117 | `collections_marshal_without_setcount_uses_the_fallback_read_loop`, `collections_marshal_with_setcount_keeps_the_bulk_read_path` |
| KI-51 | private/protected 중첩 메시지의 `[ModuleInitializer]` → CS8814, 진단 없음 → **MSGPROT019** 신설 | `MSGPROT019_private_nested_message_is_rejected_instead_of_emitting_cs8814`, `nested_messages_with_public_or_internal_accessibility_are_still_generated`, `protected_internal_nested_message_keeps_its_module_level_registration` |
| KI-52 | 생성 멤버 이름 충돌(CS0102/0111)·`ref struct`·키워드 멤버명이 진단 없이 컴파일 실패 → **MSGPROT020** 신설 | `MSGPROT020_member_named_MessageId_is_rejected_instead_of_emitting_cs0102`, `MSGPROT020_deserialize_with_an_in_parameter_is_rejected`, `members_that_only_resemble_generated_names_are_still_generated`, `MSGPROT010_ref_struct_message_is_rejected_from_generation`, `keyword_member_names_are_emitted_verbatim_on_the_write_and_read_paths` |
| KI-53 | 제네릭 판독이 ClassId 3바이트를 검증 없이 버림 → 다른 구성의 조용한 재해석 | `GenericClassIdValidationTests`(4) |
| KI-54 | 수신 측 object 디스패치에 회복 경로 없음 → 첫 패킷 `KeyNotFound` | `ReceiveSideRegistrationTests`(4 — `a_throwing_module_initializer_surfaces_as_type_initialization_exception` 포함) |

기본 동작을 강화한 수정(KI-45·46·47·48·53)은 모두 ① 손상·악성 입력이 예외가 되는 테스트 ② 정상 프레임 결과가 같음을 보이는 역방향 가드를 함께 갖는다. 각 항목의 이빨 확인(수정을 되돌리면 실패) 결과는 [Known-Issues](../06-Troubleshooting/Known-Issues.md) KI-44~54 본문에 적었다.

## 4. 실사용 장애 시나리오

| # | 시나리오 | 현재 방어(코드 위치) | 증명하는 테스트 | 판정 |
| --- | --- | --- | --- | --- |
| 1 | 악성·잘린·변조 패킷(헤더 위조·미등록 ID·타입 착오·참조 태그·음수 길이·bool 변조) | `MessageSerializer.Deserialize.cs` 최상위 가드, 생성 헤더 4바이트 비교, KI-36 태그 검사, KI-45/46 판독 강화, KI-53 ClassId 대조 | `DeserializerFuzzTests.mutated_frames_are_either_cleanly_rejected_or_round_trip_idempotently`, `RoundTripTests.bytes_of_a_different_type_are_rejected_at_the_header`, `forged_nonid_header_is_rejected_by_the_one_byte_comparison`, `UnknownReferenceKindTests.*`, `BooleanStrictnessTests.*`, `CollectionGuardTests.negative_length_prefix_below_minus_one_is_rejected_for_every_collection_shape` | 충분(이번 강화 포함) |
| 2 | 다중 스레드 동시 직렬화·등록 경합 | 클레임 선점+롤백 `MessageSerializer.cs`, volatile 캐시, `ConcurrentDictionary` 디스패치 표 | `ConcurrentRoundTripStressTests.concurrent_mixed_type_round_trips_never_cross_type_boundaries`, `SerializerCacheTests.concurrently_registering_the_same_type_with_different_delegates_fails_exactly_one_side_and_the_cache_holds_only_the_winner`, `PooledBufferCopyOwnershipTests.concurrent_dispose_of_copies_returns_to_pool_exactly_once` | 충분 |
| 3 | GC·메모리 압박과 버퍼 풀 무결성 | writer 증설 반납, 공유 Owner, `Interlocked.Exchange` 원자 회수(KI-44), 요소 최소 크기 가드(KI-48) | `WriterAbortPoolIntegrityTests.pool_stays_clean_after_serialization_aborted_by_throwing_getter`, `abort_on_pooledbuffer_path_keeps_subsequent_pooled_round_trips_exact`, `CollectionGuardTests.decimal_collection_count_exceeding_remaining_bytes_throws_before_allocation` | 충분 |
| 4 | 대형·깊은 메시지 | reader/writer 깊이 상한 64 + KI-47 값 타입 재귀 가드, `long` 증설 산술 | `NestingDepthTests.nesting_beyond_the_default_limit_is_rejected_with_invaliddataexception_instead_of_stack_overflow`, `deep_chain_serialization_is_rejected_with_invalidoperationexception_instead_of_stack_overflow`, `recursive_struct_read_beyond_the_default_limit_is_rejected_with_invaliddataexception`, `WriterGrowthTests.grow_capacity_stays_non_negative_and_keeps_headroom_beyond_1gb` | 충분 |
| 5 | 피어 버전 불일치 | 헤더 MessageId 검증(KI-5), 선택형 `DeserializeExact`, KI-53 구성 ClassId 대조, ADR-0006 레이아웃 동결 | `WireAndBufferTests.generic_entry_rejects_frames_with_remaining_bytes`, `NetStandardFallbackTests.deserialize_exact_rejects_trailing_bytes_on_fallback_path`, `GenericClassIdValidationTests.frame_of_another_construction_is_rejected_by_the_direct_generic_entry` | 충분(스키마 진화는 잔존 제약) |
| 6 | IL2CPP·AOT(netstandard2.1 폴백) | `CollectionsMarshal` 부재 시 폴백 루프 방출(KI-50 분리), 정적 추상 미사용, `ModuleInitializer` 폴리필 | `NetStandardFallbackTests.fixture_assembly_targets_the_netstandard2_1_profile`, `all_five_fallback_collection_shapes_round_trip`, `fallback_list_bulk_allocation_guard_executes`, `read_side_nesting_depth_guard_executes_on_fallback_path` | 부분 — 폴백 생성 코드는 실행 검증, **실제 Unity 에디터 로드·IL2CPP 빌드는 미검증**(§6) |
| 7 | 예외 발생 후 상태 일관성 | 등록 롤백, 던지지 않는 cctor + 복구 블록, 컨텍스트 null 거부, 깊이 0 클램프 | `SerializerCacheTests.early_access_running_the_cctor_first_still_recovers_via_later_delegate_registration`, `registration_failed_by_validation_rolls_back_the_claim_so_reregistration_is_possible`, `registergenericconstruction_failure_rolls_back_the_classid_too`, `ReferenceContextTests.context_remains_unpoisoned_and_usable_after_a_rejection` | 충분 |
| 8 | 수신 전용 프로세스의 등록 시점(모듈 이니셜라이저 지연 실행) | `MessageSerializer.RegisterAssembly(Assembly)`(KI-54) + 미등록 예외의 회복 안내 | `ReceiveSideRegistrationTests.a_throwing_module_initializer_surfaces_as_type_initialization_exception`, `ReceiveSideRegistrationTests.unregistered_id_failure_names_the_wire_decomposition_and_the_receive_side_recovery`, `register_assembly_publishes_the_generated_registrations_of_a_loaded_protocol_assembly` | 충분(문서 절차 포함) |
| 9 | 프레임 크기 상한·레이트 제한 | — | — | **범위 밖** — DS_Communication 책임 |

## 5. 잔존 제약 · 제안 (금지된 변경이 필요해 이번에 고치지 않은 것)

| 항목 | 영향 | 현재 완화책 | 필요한 변경 |
| --- | --- | --- | --- |
| KI-29 구체 베이스 멤버의 파생 필드 유실 | 베이스 타입 멤버로 직렬화하면 파생 필드가 빠진다 | `MSGPROT012` 경고로 컴파일 타임 가시화, `Serialize(object)` 로 우회 | **와이어 포맷 변경**(필드 태그 도입) — ADR-0006 재검토 필요 |
| KI-34 공유 인스턴스의 조용한 타입 좁힘 | 같은 인스턴스를 베이스·파생 멤버에 공유하면 좁은 쪽으로 복원 | 판독 시 타입 검사로 안내 `InvalidDataException`(블라인드 캐스트 제거) | **와이어 포맷 변경** |
| ADR-0006 와이어 스키마 진화 미지원 | 필드 추가·제거·순서 변경 시 피어가 프레임을 재해석 | `DeserializeExact`(선택), 타입·구성 단위 ClassId 대조(KI-53), 배포 시 버전·재생성 동시 롤링 | **와이어 포맷 변경**(최대 리스크로 문서화됨) |
| KI-10 생성기 증분 CPU | 편집마다 생성기 재실행(IDE 체감) | 없음(측정 후 연기) | 생성기 파이프라인 재설계 — goal 범위 밖으로 확정 |
| `System.Buffers`/`System.Memory` 중복 의존 | Unity 측 DLL 중복 참조 위험 | 컴파일에는 미사용(`netstandard 2.1.0.0` 만 참조) | **의존성 변경** — 금지 범위 |
| 테스트 하네스 3벌 복제(`NestingDepthTests`·`ReceiveSideRegistrationTests`·`GeneratorDiagnosticTests`) | 참조 집합·드라이버 옵션이 바뀌면 3곳을 함께 고쳐야 하고, 한 곳만 고치면 조용히 갈라진다 | 세 벌 모두 이제 생성기 진단 0·생성 컴파일 오류 0·`AD0001` 부재를 단언하므로 갈라져도 테스트가 실패한다(2026-11-10 보강). `AD0001` 가드는 하네스 2곳에 개별 단언으로 들어가 호출지 단언과 3벌 공존 | 공용 internal 헬퍼로 통합하고 `AD0001` 가드를 그 헬퍼 1곳으로 올린다 — 제품 결함이 아니라 구조 부채 |

### 6. 미검증 항목 (상용 배포 전 반드시 실측)

| 항목 | 영향 | 현재 완화책 | 필요한 검증 |
| --- | --- | --- | --- |
| 실제 Unity 에디터에서의 생성기 로드 | 로드에 실패하면 생성 코드가 아예 없어 컴파일 불가 — 이 라이브러리의 존재 이유가 무너진다 | 생성기 어셈블리가 `Microsoft.CodeAnalysis.CSharp 4.3.0` 기준이고 저장소 빌드·테스트가 그 참조로 성립한다(`Source/MessageProtocol.CodeGenerator/MessageProtocol.CodeGenerator.csproj`). Unity 내장 Roslyn 버전 호환은 코드로 확인 불가 | Unity 6 프로젝트에 패키지를 넣고 `MessageCodeGenerator` 로드·생성 성공을 에디터 로그로 확인 |
| IL2CPP·Mono 의 모듈 이니셜라이저 실행 | `<Module>..cctor`(C# 9 `[ModuleInitializer]`)가 실행되지 않으면 수신 디스패치가 미등록 상태로 남아 첫 패킷이 실패한다 | 등록이 지연 실행되는 환경을 위해 `MessageSerializer.RegisterAssembly(Assembly)`(KI-54)를 추가했고, 미등록 예외 메시지가 회복 절차를 안내한다 | IL2CPP 빌드에서 `RegisterAssembly` 호출 후 object 디스패치 수신이 동작하는지 실측. `RuntimeHelpers.RunModuleConstructor` 가 두 런타임에서 동작하는지도 함께 |
| IL2CPP Managed Stripping(High) | 제네릭 구성의 리플렉션 전용 경로(`GetMethods`/`CreateDelegate`)와 값 타입 AOT 인스턴싱이 잘리면 런타임 등록이 실패한다 | `link.xml` 보존 안내를 문서화하지 않은 상태 — 스트리핑 강도가 낮은 설정에서는 문제 없음 | High 스트리핑 빌드에서 제네릭 구성 왕복 실측 |
| Core netstandard2.1 바이너리 실행 | 테스트는 Core **net6.0** 자산을 로드한다. netstandard2.1 자산 자체의 실행은 미검증 | 폴백 **생성 코드**는 `NetStandardFallbackTests` 로 실행 검증했고, Core 의 netstandard2.1 표면은 net6.0 과 같은 소스다 | netstandard2.1 단독 소비자(Unity)에서 왕복 실측 |
| ARM 메모리 모델(KI-39) | 약한 메모리 순서에서 풀 회수·캐시 게시가 이론적으로 경쟁할 수 있다 | `Interlocked`/`Volatile` 로 게시하고 x64 에서 스트레스 테스트 통과 | ARM64 실기 회귀 |
| net6.0/net7.0 소비자 빌드 | KI-50 은 "생성 텍스트에 `SetCount` 부재"로만 고정했고 실제 TFM 빌드는 미실시 | `TryEmit(hasAsSpan:true, hasSetCount:false)` 프로필로 그 TFM 의 표면을 흉내 내 생성·컴파일한다 | net6.0/net7.0 대상 프로젝트에서 생성 코드 빌드 |

## 7. 게이트 결과

| 게이트 | 결과 |
| --- | --- |
| `dotnet clean` → `dotnet build MessageProtocol.sln -c Release` (단발, 재시도 0) | 오류 0, 경고 8(기존 종류: CS8619·xUnit1040·xUnit1031 — 테스트 프로젝트 한정) |
| `dotnet test MessageProtocol.sln -c Release` | net8.0 379/379, net9.0 379/379, 실패 0 (기준선 332) |
| `dotnet run --project Sandbox/MessageProtocol.Sandbox -c Release` | 종료 코드 0 (ALL SCENARIOS PASSED) |
| 버전 | `Source/Directory.Build.props` = 3.2.1 유지 |
| 게이트 영수증 | `artifacts/gates/run-1c8f489.log` — 위 명령의 원문 출력(명령 에코·exit 코드·재시도 0). `dotnet build -t:Rebuild` 는 게이트가 아니다 — 16:15 측정 3회 중 1회 `CS0006` 실패, 18:09(`d23ce92`) 재측정 4회 전부 오류 0(`artifacts/gates/rebuild-runs.log`). 4회 초록은 결정성의 증명이 아니므로 게이트로 쓰지 않는다. reviewer 원문의 `NOT_VERIFIED(1) 379/379` 는 그 세션에 넘긴 영수증이 `034f5ef`(377개)뿐이었기 때문이며, 같은 리비전 영수증 `run-1c8f489.log` 는 379/379 를 기록한다. |
| Legacy/ | 변경 0 |
| 의존성 | csproj·props PackageReference 추가·제거 0 |
| 와이어 기대값 | 기존 테스트의 와이어 바이트 기대값 변경 0 |

## 관련

- [Commercial-Readiness-Review](./Commercial-Readiness-Review.md)
- [Known-Issues](../06-Troubleshooting/Known-Issues.md)
- [Feature-Spec](../02-Architecture/Feature-Spec.md)
- [Public-API](../03-Reference/Public-API.md)
