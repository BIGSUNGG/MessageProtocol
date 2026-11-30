# Changelog

문서 변경 기록. 최신이 위.

## 2026-12-01 (19) (최종 감사 MP 수정 3건 · 3.6.5)

최종 감사 3차(`.crew/audit/final3/MP/findings.md`)의 MP-SEC-003(Low) 수정과 S3 문서 2건 처리를 마감했다. 와이어 바이트·지문·골든 카탈로그는 불변이다(재생성 없음).

- **MP-SEC-003 (Low) — `ReadFrameBoundedCollectionLength()` 가 프레임 경계를 직접 검사한다.** 접두사를 읽은 뒤 `개수 > Remaining` 이면 `EndOfStreamException("Collection length prefix exceeds the remaining buffer.")` 으로 거부한다. 종전에는 이 멤버가 접두사만 돌려주고 경계 검사는 생성 판독의 `개수×요소크기 ≤ Remaining` 선검사에만 있었으므로, 문서가 지원 경로로 명시한 손으로 쓴 메시지(`public static T Deserialize(ref MessageBufferReader)`)가 위조 접두사로 프레임 밖까지 읽거나 `new byte[len]` 로 프레임보다 큰 할당을 할 수 있었다. 1바이트 고정 원소는 디코딩 가능한 프레임이면 항상 `개수 ≤ Remaining` 이므로 **합법 프레임은 거부되지 않고**, 생성 판독은 같은 조건·같은 예외를 다시 검사하므로 생성 경로의 동작은 바뀌지 않는다. `-1`(null)·음수(≠-1) 정책은 그대로다.
- **예외 선택 — `EndOfStreamException`.** 지시문에는 `InvalidDataException` 이 적혀 있었지만, 클래스 계약("Reads past the end throw EndOfStreamException")·findings 제안·ADR-0012 §4.1·생성 판독의 선검사가 모두 `EndOfStreamException` 이다. 같은 손상 프레임에 대해 손으로 쓴 판독과 생성 판독이 다른 예외를 던지면 계약이 갈라지므로 `EndOfStreamException` 을 택했다(코디네이터 부재로 자체 결정, 보고서에 명시).
- **회귀 테스트 2건.** `frame_bounded_length_within_the_remaining_bytes_passes`(경계 내 3개 통과·`Remaining` 보존·`-1` null 통과), `frame_bounded_length_above_the_remaining_bytes_throws_before_allocation`(5개/4바이트, `int.MaxValue`/0바이트 → `EndOfStreamException`·메시지 고정). **되돌림 프로브**: 검사를 제거하고 실행하면 경계 초과 테스트가 `Assert.Throws() Failure: No exception was thrown` 으로 실패하고 경계 내 테스트는 통과함을 확인한 뒤 원복했다.
- **MP-ARCH-021 (S3, 문서) — `Memory<byte>`/`ReadOnlyMemory<byte>` 컬렉션 멤버 지원 서술 6곳 정정.** 생성기는 `Memory<>`/`ReadOnlyMemory<>` 를 컬렉션 원소 타입으로 인식하지 않고 `MSGPROT006` 으로 거부한다(`SerializationGraph.TryGetCollectionElementType` 는 배열·`List<>`/`IList<>` 만 처리). `MessageBufferReader` XML doc, Feature-Spec 2곳, Public-API, ADR-0012, 이 Changelog(3.6.4 항목)에서 지원 서술을 제거하고 미지원(`MSGPROT006`)을 명시했다. README·스킬도 실제 지원 범위로 맞췄다.
- **MP-ARCH-020 (S3, 기록만) — 고정 크기 다바이트 원소의 writer/reader 비대칭.** `int[]`/`double[]`/`char[]`/`List<long>` 같은 원소는 생성 판독의 `길이×요소크기 ≤ Remaining` 정확 검증이 이미 증폭을 차단하므로 `DefaultMaxCollectionLength` 가 막을 증폭이 없고, 100만 개를 넘는 합법 프레임만 거부한다(라이터는 200만 개 `int[]` 를 쓰지만 기본 리더는 거부). 수정은 범위 밖으로 두고 Feature-Spec 컬렉션 절에 1줄로 명시했다(정책 변경은 별도 결정).
- **검증** — `dotnet build MessageProtocol.sln` 경고 0·오류 0. `MessageProtocol.Tests` net8.0·net9.0 각각 **573 통과·실패 0·건너뜀 0**(571 → **+2**). 골든 카탈로그(`Test/MessageProtocol.Tests/Contracts/message-catalog.json`) 재생성 없음. 버전 3.6.5. 리뷰어 게이트는 이 지시가 서브에이전트를 금지하므로 실행하지 않았고(자체 리뷰로 대체), 보고서에 명시했다. 보고서: `.crew/audit/lfeat/MP_fix8_report.md`.

## 2026-12-01 (18) (byte[] 대용량 페이로드 회귀 수정 · 3.6.4)

3.6.3 이 "배열·List 에도 개수 상한" 을 적용하면서 **정상적인 대용량 바이트 페이로드**를 거부하는 호환성 회귀를 만들었다. DS_RPC E2E `TcpTransportTests.Tcp_carries_a_large_payload`(1,000,000자 문자열 에코)가 3.6.3 핀에서 100% 실패(`System.InvalidOperationException: RPC session disconnected (Remote)`)하고 3.6.2 핀에서는 통과한다 — DRPC 는 호출 파라미터를 `byte[]` 로 직렬화하므로 1MB+ 페이로드가 `ReadCollectionLength()` 의 `DefaultMaxCollectionLength`(1,000,000)에 걸려 서버가 프레임을 거부했다. 와이어 바이트·지문·골든 카탈로그는 불변이다(재생성 없음).

- **상한 적용 범위를 원소 타입으로 좁힌다.** 원소가 프레임 자체로 이미 제한되는 타입 — 1바이트 고정인 `byte`·`sbyte`(`byte[]`·`sbyte[]`, `List<byte>`·`List<sbyte>`) — 은 앞으로 `MessageBufferReader.ReadFrameBoundedCollectionLength()` 로 접두사를 읽어 **개수 상한을 적용하지 않는다**. 근거: 원소가 1바이트 고정이라 할당이 프레임 잔여 바이트에 비례하고(개수 > 잔여 바이트면 할당 전에 `EndOfStreamException`; 이 검사는 3.6.5 부터 이 멤버가 직접 수행한다), 상한이 막을 증폭이 존재하지 않는다. 반대로 상한을 적용하면 합법 프레임이 거부된다. `Memory<byte>`/`ReadOnlyMemory<byte>` 멤버는 실제로는 미지원이며 생성 시 `MSGPROT006` 이다(3.6.5 문서 정정).
- **그 밖의 원소 타입은 상한 유지**(MP-SEC-002 의도 보존): `string`·중첩 메시지·컬렉션·`int`/`double` 등 고정 크기 다바이트 원소, `byte` 기반 enum. `ReadCollectionLength()` 는 그대로이며 `-1`(null)·음수(≠-1) 거부 정책을 새 메서드와 공유한다(공통 접두사 읽기를 private `ReadCollectionPrefix()` 로 추출). 생성기의 판정은 `IsFrameBoundedElement`(SpecialType `System_Byte`/`System_SByte` 한정) 하나이며, 방출 지점은 벌크 배열 읽기·`SetCount` 벌크 List 읽기·비-`SetCount` 벌크 List 읽기 3곳이다(요소 루프·가변 크기 경로는 종전대로 `ReadCollectionLength()`).
- **회귀 테스트.** ① `byte_array_payload_above_the_default_cap_round_trips`(1.5MB `byte[]`, 프레임이 실제로 상한을 넘는지까지 단언), `byte_list_payload_above_the_default_cap_round_trips`(1.5M `List<byte>`/`IList<byte>` 경로) ② `fixed_size_array_length_above_the_default_cap_throws_before_allocation`·`array_length_above_the_default_cap_throws_before_allocating`·`array_and_list_lengths_are_held_by_the_collection_cap` 를 `int[]` 로 옮겨 상한 유지 확인(픽스처에 최상위 `int[]` 멤버가 없어 `JaggedArrayMessage.Grid` 의 원소 배열을 쓴다 — 골든 카탈로그 고정 때문에 픽스처 추가 불가), `string[]` 은 종전 테스트가 그대로 덮는다 ③ `only_byte_element_collections_skip_the_count_cap` 이 방출 텍스트를 고정(`byte[]`·`sbyte[]`·`List<byte>`·`List<sbyte>` = 프레임 한계 4회, `int[]`·`List<int>`·`string[]` = 개수 상한 3회) ④ **되돌림 프로브**: `IsFrameBoundedElement` 를 `false` 로 되돌리면 ①의 두 테스트가 `Collection length 1500000 exceeds the maximum of 1000000` 으로 실패함을 실제로 실행해 확인하고 원복했다(상한 유지 케이스 2건은 그대로 통과 = ②의 독립성 확인).
- **검증** — `dotnet build` 경고 0·오류 0. `MessageProtocol.Tests` net8.0·net9.0 각각 **571 통과·실패 0·건너뜀 0**(568 → **+3**). 골든 카탈로그(`Test/MessageProtocol.Tests/Contracts/message-catalog.json`) 재생성 없음. 보고서: `.crew/audit/lfeat/MP_fix7_report.md`.
- **버전** — **3.6.4 (patch)**: 공개 API **추가** 1건(`MessageBufferReader.ReadFrameBoundedCollectionLength()`) — 기존 API·와이어·지문 불변. 3.6.3 이 거부하던 대용량 바이트 페이로드가 다시 수용되므로 소비자 관점에서는 동작 복원이다(반대 방향 회귀 없음: `byte` 외 컬렉션의 상한은 그대로).

## 2026-12-01 (17) (최종 감사 수정 4건 · 3.6.3)

`.crew/audit/final/MP/findings.md` 의 미해결 4건을 모두 닫았다. 결정적 계약(정렬·중복·개수 상한)을 **읽기 쪽에서도 강제**하고, 예약 접두사 누락과 UTF-8 예약 낭비를 고쳤다. 와이어 바이트·지문·골든 카탈로그는 불변(재생성 없음)이다.

- **MP-SEC-002 (M) — 개수 상한이 배열·List 에도 적용된다.** 생성기가 `T[]`·`List<T>` 길이를 생 `reader.ReadInt32()` 로 읽던 5개 지점(고정 크기 배열·가변 크기 배열·`SetCount` 벌크 List·비-`SetCount` 벌크 List·요소 루프 List)을 `reader.ReadCollectionLength()` 로 통일하고, 생성 코드의 중복 음수 검사를 지웠다(리더가 이미 거부). 상한을 낮춘 소비자에서 배열·List 가 dictionary/set 과 **동일하게** 방어되는지 회귀 테스트로 고정했다(`array_and_list_lengths_are_held_by_the_collection_cap`, `array_length_above_the_default_cap_throws_before_allocating`, `CollectionGuardTests` 의 세 케이스, netstandard 폴백 경로는 KI-17 테스트를 상한 이하 값으로 조정해 남은-버퍼 가드 자체를 계속 검증). **의도된 동작 변경**: 100만 개를 넘는 배열/List 프레임은 이제 `InvalidDataException` 이다(정당하게 큰 컬렉션은 리더 상한을 올린다 — 예외 메시지가 생성자 사용법을 안내). 와이어·지문 불변.
- **MP-ARCH-015 (S2) — 실제로 방출되는 헬퍼 이름 전체를 예약한다.** `__ReadPayloadHeader_{suffix}`·`__PopulatePayloadExisting_{suffix}` 는 종전 접두사(`__ReadPayload_`·`__PopulatePayload_`)의 `StartsWith` 에 걸리지 않아 **CS0102 만 나고 MSGPROT020 은 없었다**. 예약 목록에 두 접두사를 추가하고, "짧은 접두사가 이 둘을 덮는다"는 거짓 주석을 고쳤다. 진단 테스트 2건(`MSGPROT020_header_helper_name_…`, `MSGPROT020_populate_existing_helper_name_…`)이 각각 Error·생성 차단·컴파일 오류 0 을 단언한다. 기존 `members_that_only_resemble_generated_names_are_still_generated` 는 그대로 통과한다(과잉 예약 없음).
- **MP-ARCH-016 (S2) — reader 가 정렬·중복 계약을 검증한다.** 각 dictionary/set 엔트리를 직전 키/요소와 **같은 비교자**(`StringComparer.Ordinal` / `Comparer<T>.Default`)로 비교해 `>= 0` 이면 `InvalidDataException` 이다. 이 라이터는 정렬·동률 거부를 이미 강제하므로 그런 프레임은 위조·제3자 생성이고, 종전 동작은 dictionary 에서 값을 조용히 덮고(`dict[key]=value` 마지막 값 승리) set 에서 중복을 삼켰다. 비용은 엔트리당 비교 1회, 와이어·지문 불변, ADR-0012 §2 를 개정했다. 테스트: 중복 키·내림차순 키·Ordinal 역순 문자열·중복 요소·내림차순 요소 거부 5건, 정상 프레임 수용 1건, **되돌림 프로브** 1건(생성 코드에서 순서 검사를 지우면 `generated_read_code_enforces_the_ascending_contract` 가 실패).
- **MP-PERF-002 (P2) — `WriteString` 의 ASCII 우선 예약.** 종전에는 모든 문자열이 최악 상한(`4 + 3×charCount + 3`)을 예약했다. ASCII(7비트)만 있으면 UTF-8 크기가 문자 수와 같으므로 `4 + charCount` 를 예약하고, 비ASCII·서로게이트가 하나라도 있으면 종전 상한을 쓴다(과소 예약 불가). 지배 비용은 1회 char 스캔(할당 없음)이고 와이어 바이트는 동일하다. 실측(Release, `IBufferWriter` sink + 대여 버퍼, 동일 프로브):

| 케이스 | before | after |
| ----- | ------ | ----- |
| 1만 ASCII, 대여 용량 / 길이 | 32,768 / 10,004 B | **16,384** / 10,004 B |
| 1만 ASCII, sink `GetSpan` 최대 요청 | 30,007 B | **10,004 B** |
| 1천 ASCII, 대여 용량 / 길이 | 4,096 / 1,004 B | **1,024** / 1,004 B |
| 1만 비ASCII, 대여 용량 / sink 요청 | 32,768 / 30,007 B | 32,768 / 30,007 B (불변) |

- **검증** — `dotnet build` 경고 0·오류 0. `MessageProtocol.Tests` net8.0·net9.0 각각 **568 통과·실패 0·건너뜀 0**(556 → **+12**). 골든 카탈로그(`Test/MessageProtocol.Tests/Contracts/message-catalog.json`) 재생성 없음 — 와이어·지문·메시지 집합 불변. 보고서: `.crew/audit/lfeat/MP_fix6_report.md`.
- **버전** — **3.6.3 (patch)**: 공개 API 표면 추가 없음(동작 강화·성능). 단 상한 초과 배열/List 프레임 거부는 런타임 동작 변경이므로 소비자는 릴리스 노트를 확인한다.

## 2026-11-30 (16) (CI 빌드 실패 수정 · 3.6.2)

태그 푸시 워크플로 run 46393736739 가 클린 체크아웃에서 `MSB3030`(테스트가 복사하는 `Assembly-CSharp.dll` 부재)로 실패한 원인을 닫았다. 원인은 픽스처가 솔루션 밖 프로젝트라 MSBuild 가 ProjectReference 빌드에서 `Configuration` 전역 속성을 제거해(`Microsoft.Common.CurrentVersion.targets:1866`) 기본값 Debug 로 떨어지고, 복사 타깃은 `bin/$(Configuration)`=Release 를 읽은 것이다.

- **빌드 순서·구성 보장** — `MessageProtocol.UnityConsumerFixture` 를 솔루션(Test 폴더, `MessageProtocol.UnityEngineStub` 동반)에 추가하고, `MessageProtocol.Tests` 의 복사 타깃이 `MSBuild` 태스크로 픽스처를 `Configuration=$(Configuration)`·`RemoveProperties=TargetFramework` 로 명시 빌드한 뒤 복사한다. ProjectReference 에도 `SetConfiguration` 을 붙여 참조 빌드가 같은 구성을 쓰게 했다.
- **부재 시 거짓 통과 금지** — 픽스처 테스트를 `UnityConsumerFixtureFactAttribute` 로 바꿔 산출물이 없으면 검색 시점 `Skip` 사유(`Unity consumer fixture is missing: <경로> …`)와 함께 건너뛴다. xunit v2 에는 런타임 skip 이 없어 이 방식이 유일한 비통과 수단이다. 워크플로 테스트 단계에 `--logger "console;verbosity=normal"` 을 붙여 사유가 CI 로그에 남게 했다.
- **검증** — 픽스처 `bin`/`obj` 를 지운 상태(클린 체크아웃 상당)와 새 임시 clone 에서 `dotnet build MessageProtocol.sln -c Release` 경고 0·오류 0, `dotnet test -c Release --no-build` net8.0·net9.0 각각 **556 통과·실패 0·건너뜀 0**. 부재 경로는 픽스처 복사본을 지우고 실행해 건너뜀 1 + 사유 출력을 확인했다.
- **버전** — **3.6.2 (patch)**: 공개 API·와이어·생성 코드 바이트·패키지 내용물 불변, 빌드·테스트 하니스만 수정.

## 2026-11-30 (15) (L 기능 · Wave 4 · 리뷰 FAIL 2~6·8 수정)

리뷰(`.crew/reviews/lwave4-MP.md`)가 지적한 배포 경로 오류와 거짓 통과를 코드·테스트·문서에서 닫았다. F06(PASS)은 건드리지 않았다.

- **파일명·위치** — Unity 가 실제로 읽는 것은 `Assets/` 아래의 **정확히 `link.xml`** 뿐이다. 가이드·스킬·README 의 `messages.link.xml`·`Assets/MessageProtocol.link.xml` 안내를 전부 `Assets/<폴더>/link.xml` 로 고쳤고, `--out` 은 다른 이름을 exit 2 로 거부한다. `Packages/` 내부 `link.xml` 배치 안내는 삭제하고, UPM 배포 시 소비자가 nupkg 의 `unity~/link.xml` 을 `Assets/` 로 복사하는 절차로 서술했다.
- **검증기** — `preserve="nothing"`/`fields`/`methods`, 컨테이너 어셈블리명 불일치, 타입의 컨테이너 소속 변경, 루트 레벨 `<type>`, Core 어셈블리명 변경·엔트리 누락, 필수 타입 누락을 모두 실패로 판정한다. 타입 루팅은 `(어셈블리, 타입)` 키와 명시적 `preserve="all"` 로만 인정한다.
- **도구 견고성** — `ReflectionTypeLoadException`·타입 로드 실패를 `cannot verify` 진단 + exit 3 으로 처리한다(비정상 종료 127 제거). `Assembly-CSharp.dll`+`UnityEngine.CoreModule` 픽스처로 고정했다.
- **패키지 검사** — `--package` 가 실제 nupkg 의 `unity~/link.xml` 존재·스키마·Core 루트를 검사하고, `scripts/check-unity-linkxml` 이 `dotnet pack` 후 양쪽 패키지를 확인한다.
- **변조 fixture** — `--verify-mutations` 가 5종 변조(보존 수준·컨테이너명·루트 타입·Core 이름·타입 누락)를 전부 거부해야 통과하며, 스크립트가 이를 게이트로 실행한다. 실측: 5/5 rejected, 양쪽 `package OK`.
- **테스트** — `UnityLinkManifestVerifierTests.cs` 신규. UnityLink 테스트 net8.0 24건, 전체 `MessageProtocol.Tests` net8.0·net9.0 각각 **556 통과·실패 0·건너뜀 0**(543 → +13). 되돌림 프로브로 보존 수준·컨테이너 소속·Core 이름 변경·nupkg 패키징을 각각 되돌리면 해당 테스트가 실패함을 확인했다.
- **문서** — F19 스펙·ADR-0015·Packages·README·skills·본 Changelog 의 파일명/경로/깨진 문자 두 곳(제목 접두 `L` 뒤, 검증 문장 `초…의`)을 `L 기능`·`초안의`로 수정했다.

## 2026-11-30 (14) (L 기능 · Wave 4 · MP-F04 · MP-F06 정책 종결 · 3.6.1)

MP-F04 는 **배포 산출물**을 추가했다 — 공개 API·와이어·생성 코드 바이트는 불변. MP-F06 은 **구현하지 않고 정책으로 종결**했다(전송 계층 중복 회피).

### MP-F04 — Unity 링커 산출물(`link.xml`·IL2CPP)

- **패키지 산출물** — `MessageProtocol`·`MessageProtocol.Core` nupkg 에 `unity~/link.xml` 을 동봉한다(정본 `Source/MessageProtocol/link.xml`). 내용은 `<assembly fullname="MessageProtocol.Core" preserve="all" />` 한 줄 — 등록·해석의 리플렉션 폴백은 필요한 멤버를 정적으로 알 수 없어 어셈블리 전체 보존이 유일한 안전 최소다. `preserve` 생략 시 전체 보존이라는 암묵 규칙에 기대지 않도록 **명시**했다.
- **소비자 매니페스트 도구** — 신규 `Test/MessageProtocol.UnityLink` (net8.0 exe, 공개 API 없음, 솔루션 미포함 — ContractSnapshot 과 같은 경계). 빌드된 소비자 어셈블리를 리플렉션해 `IMessageSerializable<>` 구현 타입 전수에 `preserve="all"` 타입 엔트리를 생성하고(`--out`), 스키마·전수 포함을 검사하며(`--check`), 배포 파일 스키마도 검사한다(`--validate`). 이름은 IL 규약(중첩 `+`→`/`, 제네릭 정의 `` `1 `` 유지), 닫힌 구성은 생성 모듈 초기화자의 정적 `RegisterGenericConstruction<>` 호출로 이미 보존되므로 넣지 않는다.
- **자동 주입 없음** — MSBuild 타깃으로 소비자 빌드에 끼워 넣지 않았다(Unity 는 MSBuild 를 돌리지 않는다). 명시적 1회 명령이다.
- **검증 스크립트** — `scripts/check-unity-linkxml`(+`.cmd`): 배포 파일 스키마 → Tests+NetStandardFixtures 매니페스트 생성 → `--check` 전수 포함.
- **가이드** — [Unity 연동 가이드](../Guides/Unity-Integration.md) — 설치 3경로, UPM 호환 배치(`Packages/com.ds.messageprotocol/` + `package.json` + `RoslynAnalyzer` 라벨), `Assets/<폴더>/link.xml` 2개 운용(정확한 파일명·패키지 내부 무시), 증상별 진단, 보증/비보증 표.
- **버전** — **3.6.1 (patch)**: 소비자 코드 재컴파일 이유가 없다(선례 3.2.1).

검증: 빌드 경고 0·오류 0, `MessageProtocol.Tests` net8.0·net9.0 각각 **543 통과·실패 0·건너뜀 0**(532 → +11). 스크립트 실측 `link.xml covers all 74 message types in 2 assembl(y/ies)`. 되돌림 프로브: 생성 매니페스트에서 타입 엔트리를 지우면 누락 탐지 테스트가 실패한다 — 초안의 "어셈블리 속성 생략 = 전체 보존" 오판을 이 프로브가 실제로 잡았다(수정: 자식이 있으면 컨테이너로 간주). **한계: 실제 IL2CPP 스트리핑 빌드는 저장소 CI 범위 밖** — Unity 배치모드가 없어 UniNet 샌드박스에서 수동 검증한다.

### MP-F06 — 압축: 구현하지 않음(정책 종결)

- **결정** — DS_Communication 이 파이프라인 계층 압축을 이미 제공한다(3.1.0 `CompressionEnabled`, 기본 false, Brotli Fastest, `CompressionThresholdBytes` 512, `MaxDecompressedFrameBytes` 4MB, 와이어 길이 접두사 상위 비트). MP 레벨 압축은 같은 일을 두 계층에서 하는 중복이므로 **구현하지 않는다**(하향 구현 원칙).
- **기록** — Feature-Spec 신규 F20 이 결정과 링크를 고정하고, 같은 문서 「범위 밖」의 "압축" 항목과 일치함을 명시했다. 코드·플래그 비트·진입점 변경 0.

- **문서** — 신규 [ADR-0015](../05-Decisions/ADR-0015-unity-link-xml-artifact.md)·[Unity 연동 가이드](../Guides/Unity-Integration.md), Feature-Spec F19·F20, README(3.6.1·Unity 링커 문단·Compatibility), `Packages.md`(버전·pack 표·IL2CPP 항목), `CONTEXT.md`(버전·F1–F20·Test 도구), `skills/messageprotocol/SKILL.md`(Unity 절), 본 Changelog.
- **보고** — `.crew/audit/lfeat/MP_wave4_report.md`.

## 2026-11-30 (13) (L 기능 · Wave 3 · 리뷰 F1~F6 수정)

리뷰(`.crew/reviews/lwave3-MP.md`) BLOCK F1 은 공개 계약이 거짓이었던 사안이다: `Serialize(…, IBufferWriter<byte>)` 가 "실패 시 sink 에 아무것도 남기지 않는다"고 적혀 있었지만 sink 모드 writer 가 청크를 차는 대로 `Advance` 하므로 4KB 를 넘긴 뒤 실패하면 앞부분이 남았고, 그 실패 모드를 잡는다고 이름 붙은 테스트는 4바이트만 써서 첫 청크에 머물러 늘 통과했다. 계약을 문서로 약하게 만들지 않고 **구현을 계약에 맞췄다**. 와이어·골든·기존 진입점 바이트는 불변.

- **(F1) 원자적 송신** — `MessageSerializer.Serialize<T|object>(…, IBufferWriter<byte>)` 는 이제 payload 를 `ArrayPool<byte>` 스크래치에 먼저 직렬화하고, 성공한 뒤 완성 프레임을 `IBufferWriter<byte>.Write` **한 번**으로 복사한다. 실패하면 sink 에 **아무 바이트도 남지 않는다**. 저수준 `MessageBufferWriter.Create(IBufferWriter<byte>)` 는 그대로 남기되 계약을 명시했다 — 청크가 차는 대로 커밋하므로 **부분 프레임이 남을 수 있고**, 프레임 경계는 호출자 소유이므로 호출자가 그 프레임을 통째로 폐기하고 다음 프레임을 이어 쓴다(수신 측은 전송 계층의 프레임 길이로 판별).
- **(F1) 테스트 교체** — 이름만 걸려 있던 `Streaming_writer_discards_the_uncommitted_tail_when_disposed_without_complete`(4바이트 = 첫 청크, 늘 통과)를 지우고 ① `Streaming_serialize_leaves_the_sink_untouched_when_serialization_fails` — 5KB blob + 2000개 문자열(마지막이 lone surrogate)로 청크 경계를 넘긴 뒤 strict UTF-8 실패를 일으키고 generic·object·생성 오버로드 3경로에서 sink `WrittenCount == 0` 을 단정, ② `Streaming_writer_commits_a_partial_frame_that_the_caller_discards_at_the_boundary` — 저수준 경로가 부분 바이트를 남기면 호출자가 경계에서 폐기하고 다음 프레임이 정상 파싱됨을 고정, 를 추가했다. 되돌림 프로브(실측): sink 송신을 `Create(bufferWriter)`+`Complete()` 로 되돌리면 ① 만 실패한다.
- **(F2) `TryDeserialize` 상한** — `frameLength` 가 `MaxFrameBytes`(2146435071)를 넘으면 `ArgumentOutOfRangeException` 이다. 종전에는 `int.MaxValue` 를 받아 `bytesNeeded` 2,147,483,634 를 돌려주며 2GB 대기를 요구했고, 이는 `DeserializeFromStream`·`MessageStreamReader` 가 이미 거부하던 값이다. ReadOnlySequence 경로만 빠져 있었다. 이제 부분 읽기 보고값도 항상 상한 안이다.
- **(F3·F4·F6) 문서 정확성** — 단일 세그먼트 `First.Span` 읽기는 **관측 계약이 아니라 코드 경로 속성**임을 공개 문서·주석에 명시(할당도 풀 기반이라 구별 불가). `MessageStreamReader` 는 닫힌 스트림(EOF)도 `NeedMoreData` 로 보고한다는 한계를 문서화(EOF 와 지연을 구별하지 못한다, ADR·Public-API·CLI 스킬). 송신 표면이 둘임을 명시하고 **정규 경로는 `MessageSerializer.Serialize(…, IBufferWriter<byte>)`**, 저수준 writer 는 "실패 시 호출자가 sink 소유권을 갖는 조립 경로"로 문서화했다.
- **(F5) 수치·문구 정정** — 1MB 할당 0바이트는 **pool 더운 상태 + sink 용량 확보** 조건에서만 참이다(미리 확보한 sink 0B / 기본 `ArrayBufferWriter` 4,194,384B / `byte[]` 경로 1,048,816B). 카탈로그 "그 외 16종" → 17종.
- **문서** — `Public-API`(스트리밍 계약·상한·EOF·할당 수치), README 스트리밍 절, `skills/messageprotocol/SKILL.md`, `Feature-Spec` F17(송신 계약 두 경로·F18 오타), [ADR-0014](../05-Decisions/ADR-0014-streaming-entry-points.md) §2·§3·Consequences·검증, `.crew/audit/lfeat/MP_fix3_report.md`, 본 Changelog. (12) 항목의 잘못된 문면(부분 프레임 미잔류·할당 무조건 0·530건)은 이 항목 기준으로 정정했다.
- **검증** — 여섯 프로젝트 각각 `--no-incremental` 빌드 **경고 0·오류 0**(솔루션 단위 `--no-incremental` 은 분석기 어셈블리를 같은 실행에서 다시 빌드하는 기존 MSBuild 순서 경합으로 `CS0006`·파일 잠금 경고가 재현된다 — 이번 변경과 무관, 옛 보고서 §6 에 기존 기록). `MessageProtocol.Tests` net8.0·net9.0 각각 **532 통과·실패 0·건너뜀 0**(530 → +2). 기존 `byte[]` 와이어·골든 카탈로그 불변. 되돌림 프로브: 원자성 구현 제거 시 새 테스트 실패.

## 2026-11-30 (12) (L 기능 · Wave 3 · MP-F03·MP-F07 · 3.6.0)

두 기능 모두 **순수 추가형**이다 — 와이어·카탈로그·지문·기존 진입점 바이트와 분류는 불변, 기존 499 테스트가 그대로 통과한다. 신규 31건이 스트리밍 계약과 진단 위치를 고정한다. 버전 **3.6.0**, ADR 신규 1건([ADR-0014](../05-Decisions/ADR-0014-streaming-entry-points.md)). *(아래 F03 서술 중 sink 잔류·할당 수치는 (13) 항목에서 정정됨 — 원자적 송신으로 계약을 구현에 맞췄다.)*

### MP-F03 — 스트림·시퀀스 기반 무복사 경로

- **송신** — `MessageBufferWriter` 에 **sink 모드** (`Create(IBufferWriter<byte>, int maxNestingDepth = 64)`, `IsStreaming`, `Complete()`) 를 추가했다. 프레임 버퍼 없이 `Write*` 가 sink 의 `GetSpan` 청크에 직접 쓰고, `Complete()` 가 잔여를 커밋하며 `Dispose()` 는 **미커밋 꼬리만** 폐기한다. 청크는 차는 대로 커밋되므로 실패한 프레임의 앞부분이 sink 에 남을 수 있다 — 그래서 공개 진입점 `Serialize(…, IBufferWriter<byte>)` 는 (13) 라운드에서 **원자적**(스크래치 경유 1회 쓰기)으로 바꿨고, 저수준 sink 모드는 "부분 프레임을 호출자가 경계에서 폐기" 계약으로 문서화했다. 기존 경로는 메서드마다 `if (_sink is not null)` 분기 하나만 늘었고 기본 코드·바이트는 그대로다. sink 모드에서 `WrittenSpan`·`Capacity`·`GetSpan`·`Advance`·`PatchInt32`·`ToArray`·`ToPooledBuffer` 는 `NotSupportedException`(조용한 빈 결과로 유실을 숨기지 않는다).
- **새 진입점** — `MessageSerializer.Serialize<T>(T, IBufferWriter<byte>)`·`Serialize(object, …)`(스코프 인지 포함), `Deserialize<T>(ReadOnlySequence<byte>)`·`Deserialize(ReadOnlySequence<byte>)`(단일 세그먼트 무복사 / 다중 세그먼트는 `ArrayPool` 1회 선형화), `TryDeserialize<T>(seq, frameLength, out T, out long bytesNeeded)`(+object), `DeserializeFromStream<T>(Stream[, frameLength])`(+object), `MessageStreamReader`(`TryReadFrame<T>`, `BufferedBytes`, `NeededBytes`), `DeserializeStatus{Success,NeedMoreData}`.
- **부분 읽기** — 데이터가 모자라면 **파싱을 시작하지 않고** `NeedMoreData` + 부족 바이트 수를 돌려준다. 흐름 제어에 예외를 쓰지 않고, 스트림 경로는 필요한 만큼만 `Read` 하며 도착분을 보존한다. 프레임 손상은 종전 분류 유지(빈 입력 `ArgumentException`, 프레임 중간 EOF `EndOfStreamException`, 헤더·와이어 불법·NonId 잔여 `InvalidDataException`).
- **프레이밍** — 와이어에 길이 접두사를 넣지 않았다. `frameLength` 는 호출자(전송 계층) 소유이며, 기존 `byte[]` 경로의 바이트·NonId 길이 계약은 그대로다(ADR-0004·ADR-0006 불변 유지).
- **생성기** — 모든 메시지에 `Serialize({T}, IBufferWriter<byte>)`·`Deserialize(ReadOnlySequence<byte>)` 오버로드를 추가 방출한다. 본문은 기존 `SerializerCache<T>` 델리게이트 호출이라 와이어 생성 로직은 여전히 한 곳이다(파생 타입 숨김 때문에 `ReadOnlySequence` 쪽만 `new`).
- **이름 결정** — `Stream` 진입점을 `Deserialize(Stream)` 로 두면 `Deserialize<T>(null!)` 같은 기존 호출이 `byte[]` 오버로드와 모호해져(CS0121 — 소스 호환성 파괴) `DeserializeFromStream` 으로 분리했다.
- **할당 실측** — 1MB 페이로드에서 프레임 바이트는 두 경로가 동일하다. 할당은 조건에 따라 다르다: **pool 더운 상태 + sink 용량 확보**(`ArrayBufferWriter<byte>(1MB + 4096)`)에서 원자적 경로 **0바이트**, 기본 크기 `ArrayBufferWriter` 는 목적지 자체 성장분 4,194,384바이트, 기존 `byte[]` 경로 1,048,816바이트.

### MP-F07 — 생성기 IDE 경험

- **위치 정밀화** — 신규 `DiagnosticLocations` 가 `MSGPROT005`(id 범위)·`MSGPROT013`(카테고리 범위)·`MSGPROT018`(인자 불일치) 을 `[Message]` 의 **해당 생성자 인자**에, `MSGPROT002` 를 `partial` 이 아닌 **컨테이닝 타입**에 놓는다(이름 인자 `id: 16777216` = `NameColon` 구문도 처리, 해석 실패는 타입 위치 폴백, `CancellationToken` 관통). `MSGPROT001` 은 종전 타입 식별자 위치 유지.
- **메시지** — `MSGPROT001`("add the 'partial' modifier …")·`MSGPROT002`("nested inside '{1}', which is not partial …" — 컨테이닝 타입 이름 추가) 가 수정 방법을 문장으로 지시한다. 나머지 진단 메시지·ID·심각도 불변.
- **카탈로그 골든** — 신규 테스트가 `AnalyzerReleases.Shipped.md`+`Unshipped.md` 의 `Rule ID | Category | Severity` 행과 descriptor 표(리플렉션) 를 대조한다("Removed Rules" 는 live 로 요구하지 않음). 등재 수 정정: 문서·features.md 의 "19종" 은 stale — 실제 **22종**(Shipped 16 + Unshipped 6).
- **CodeFixProvider 기각** — `Microsoft.CodeAnalysis.Workspaces.Common` 의존성 + IDE 전용 어셈블리 배포가 Unity 6.0(Roslyn 4.3) 리스크 대비 이득보다 크다. 위치·메시지 개선이 같은 목표(IDE 안에서 고칠 곳을 즉시 알 수 있게)를 의존성 0으로 달성하며 후속 후보로 남긴다.
- **Incremental generator** — 이미 `IIncrementalGenerator` + `ForAttributeWithMetadataName` 이므로 전환 없음 → 지원 SDK/Roslyn 최소 버전 영향 없음(`RoslynAnalyzerApiVersion` 4.3.0 유지).

- **문서** — `Feature-Spec` F17·F18 및 스트리밍 행, `Public-API`(스트리밍 표·진단 위치 절·MessageSerializer 표 2행), 신규 [ADR-0014](../05-Decisions/ADR-0014-streaming-entry-points.md), README(3.6.0·스트리밍절), `skills/messageprotocol/SKILL.md`, `Packages.md` 버전, 본 Changelog.
- **검증** — `MessageProtocol.sln` 빌드 경고 0·오류 0, `MessageProtocol.Tests` net8.0·net9.0 각각 **532 통과·실패 0·건너뜀 0**(499 → +23 F03 → +8 F07 → +2 (13) 라운드). 골든 카탈로그·기존 와이어 무변경. 되돌림 프로브 3건: ① sink 송신의 원자성을 빼면(저수준 writer 로 직접 쓰기) `Streaming_serialize_leaves_the_sink_untouched_when_serialization_fails` 실패, ② 진단 위치를 타입 `Location` 으로 되돌리면 스쿼글 텍스트 단언 7건 실패, ③ descriptor 를 릴리스 노트에 올리지 않으면 카탈로그 테스트 실패.

## 2026-11-30 (11) (L 기능 · Wave 2 · 리뷰 N1~N6 수정 · 3.5.0)

Wave 2 리뷰(`.crew/reviews/lwave2-MP.md`)가 BLOCK 이었고 이 라운드에서 N1~N6 을 전부 처리했다. 계약·와이어·골든은 그대로이고, 파괴적 변경이 없어 새 ADR 은 만들지 않았다(ADR-0013 을 정정·보강).

- **(N1 필수) 스코프 어셈블리의 제네릭 ClassId 조회가 기본 스코프를 읽던 결함** — 생성된 제네릭 `Serialize`/`Deserialize` 의 ClassId 조회가 `MessageSerializer.GetGenericClassId<T>()`(기본 스코프)로 고정되어 있었다. 결과: `[assembly: MessageProtocolScope]` 어셈블리에서 (a) `[GenericMessage]` 로 등록된 구성인데도 ClassId 가 0 이라 **직렬화가 즉사**하고, (b) 읽기 기대값 0 이라 KI-5 ClassId 대조 게이트가 **휴면**해 같은 선언의 다른 구성 프레임이 조용히 재해석될 수 있었다. 수정: `MessageSerializeCodeEmitter.Method.cs` 의 두 조회를 `{registrationTarget}.GetGenericClassId<…>()` 로 방출하고(`RegistrationTarget(state.ProtocolScopeId)` → `ProtocolScope.For("billing")`), `Define.cs` 두 호출부가 `EmitState` 를 넘긴다. **기본 스코프 방출문은 바이트 단위로 동일**하다(`MessageSerializer.GetGenericClassId<…>()` 그대로).
- **(N6) 미등록 안내가 스코프를 지목** — 이름 있는 스코프에서 미등록 구성은 `ProtocolScope.For("billing").RegisterGenericConstruction` 을, 미등록 타입은 `ProtocolScope.For("billing").RegisterType(typeof(X))` 을 안내한다(각각 생성기 방출문·`MessageSerializer.Serialize.cs` 의 `GetWriterInvoker`). 종전 문면은 기본 스코프를 지목해 안내를 따르면 같은 예외를 다시 만났다. 기본 스코프 문구는 불변.
- **(N2) ADR-0013 §6 의 허구 API 표 정정** — 존재하지 않는 `MessageCatalog.Snapshot(ProtocolProtocolId)` 오버로드 행을 지웠다. 실제 표면은 `Snapshot()`, `Snapshot(ProtocolScope)`, `Verify(expected)`, `Verify(expected, ProtocolScope)`, `ProtocolIds()` 뿐이다(`MessageCatalog.cs`).
- **(N3) 클레임 해제 프로브가 실제로 관측하게 강화** — 종전 재시도 테스트는 **같은 스코프**에서 재시도해 누수를 볼 수 없었다(`ClaimTypeOwnership` 이 "이 스코프 소유" 를 성공으로 처리). 신규 `a_failed_registration_releases_the_type_claim_for_another_scope` 가 첫 스코프에서 등록을 실패시키고 **두 번째 스코프**에서 같은 타입을 등록해 소유권·디코드를 확인한다. 되돌림 프로브 측정: 등록 실패 경로에서 `ReleaseTypeOwnership` 을 빼면 이 테스트만 실패한다(종전 구문을 "해제하지 않으면 `MSGPROT101` 로 실패" 로 서술한 ADR·보고 문장은 사실이 아니므로 ADR 검증 절에서 정정).
- **(N4) 미커버 분기 3개 고정** — ① 같은 wire id 를 **두 스코프가 함께 소유**할 때는 "유일한 다른 소유자" 가드가 기능하지 않아 `KeyNotFoundException` 으로 남는다(추측 금지 계약 유지, `an_id_owned_by_two_other_scopes_is_unknown_rather_than_a_guess`; 가드를 첫 소유자 반환으로 넓히면 이 테스트가 실패한다), ② 이름 있는 스코프의 미등록 타입 안내 분기(`an_unregistered_type_names_a_registration_call_on_the_scope_it_will_be_used_in`), ③ 스코프 위임 표면 `SerializePooled`/`SerializeToWriter`/`DeserializeExact`/`DeserializeFromReader`/`RegisterType(Type)`/`RegisterHasIdMessage<T>()`/`RegisterNonIdMessage<T>()` 리플렉션 경로(`the_scope_delegated_entry_points_route_into_the_scope`, `the_reflection_registration_overloads_publish_into_their_own_scope`).
- **(N5) 위생** — `.gitignore` 에 `.crew/state/`·`.crew/audit/prune.jsonl` 추가(감사 보고서·리뷰는 계속 추적)로 "git status clean" 주장이 실제로 성립하게 했다. `README.md` 버전 표기 3.2.1→3.5.0 및 스코프 예제의 잔재 주석(`(alpha's type)`) 정리, `Packages.md` 버전 2곳 3.2.1→3.5.0.
- **문서** — ADR-0013(§5 제네릭 ClassId 조회·§6 표·Consequences 의 `object` 멤버 기본 스코프 디스패치 한계 명시·검증 절 재작성), `Feature-Spec` F16(제네릭 ClassId 행·검증 17건/499), `Public-API`(`GetGenericClassId`·생성기·자동 등록 예외 문면), README 스코프 절, `skills/messageprotocol/SKILL.md`, 본 Changelog.
- **알려진 한계(미해결, 후속)** — `object`/타입 매개변수 `T` 멤버를 가진 메시지의 생성 코드는 멤버 디스패치를 여전히 기본 스코프로 방출한다(`MessageSerializeCodeEmitter.Member.cs:442`, `:462`). 리뷰 N1~N6 범위 밖이라 고치지 않았고 ADR-0013 Consequences 에 기록했다.
- **검증** — `MessageProtocol.sln` `-c Release --no-incremental` 빌드 경고 0·오류 0, `MessageProtocol.Tests` net8.0/net9.0 각각 **499 통과·실패 0·건너뜀 0**(ProtocolScopeTests 9→17), 골든 카탈로그 기존 행 무변경. 되돌림 프로브 4건(제네릭 ClassId 조회·클레임 해제·다중 소유 가드·안내 문구)각 해당 테스트만 실패시킨다.

## 2026-11-30 (10) (L 기능 · Wave 2 · MP-F10 · 3.5.0)

- **다중 프로토콜 스코프(MP-F10, [ADR-0013](../05-Decisions/ADR-0013-multi-protocol-scopes.md))** — 한 프로세스에서 서로 다른 프로토콜이 각자의 MessageId 공간을 쓴다. `ProtocolScope` 가 등록·디스패치 테이블 7개(등록 타입·id→타입·ClassId·writer·reader·제네릭 reader·제네릭 id)를 소유하고, `MessageSerializer` 의 모든 static API 는 `ProtocolScope.Default` 로 위임하는 얇은 전달자로 바뀌었다 — 구현은 한 벌이고 시그니처·문서 주석·제네릭 핫 패스(`SerializerCache<T>` 만 읽음)는 그대로다. 신규 공개 표면: `MessageProtocolId`(값 동등성 class), `ProtocolScope.Default`/`For(string|MessageProtocolId)`, `scope` 인스턴스 등록·직렬화·역직렬화·조회 메서드, `[assembly: MessageProtocolScope("billing")]`, `ProtocolScopeMismatchException`(`DiagnosticCode`).
- **기본 스코프 불변** — `MessageSerializer.*`·`MessageCatalog.Snapshot()`/`Verify()`·`MessageContract` 6필드·골든 카탈로그·레이아웃 지문·와이어 바이트 전부 종전과 동일. 기존 482건 회귀 0(총 491, net8.0·net9.0 각각).
- **격리 규칙** — 같은 wire id 라도 스코프가 다르면 다른 타입. 한 CLR 타입은 한 스코프 소유(`MSGPROT101`, 발행 전면 되돌림·claim-first 유지), 와이어에 프로토콜 태그가 없으므로 다른 스코프에만 있는 id 의 프레임은 `MSGPROT102` 로 명시 거부(두 프로토콜 이름 포함). 두 코드 모두 `KeyNotFoundException` 파생이라 기존 catch 계약 유지.
- **생성기** — 어셈블리 어트리뷰트가 있으면 등록 호출을 `ProtocolScope.For("…").Register…` 로 **호출 지점에 인라인**(모듈 이니셜라이저 순서 무관), 없으면 종전과 바이트 단위 동일. 빈/공백 id 는 신규 `MSGPROT024`(Error). `AnalyzerReleases.Unshipped.md` 에 `MSGPROT022`·`023`·`024` 행 추가(022·023 은 코드에만 있던 누락).
- **카탈로그** — `Snapshot(scope)`·`Verify(expected, scope)`·`ProtocolIds()` 추가. 스코프별 골든 파일을 쓸 수 있고 기존 골든 파일은 그대로 통과한다.
- **버전** — `Source/Directory.Build.props` 3.4.0 → **3.5.0 (minor)**. 추가형·옵트인이라 파괴적 요소가 없어 ADR 이 메이저 업 필요 없다고 판정 → 마이그레이션 문서 불필요(ADR-0013 "버전 정책").
- **검증** — `Test/MessageProtocol.Tests/ProtocolScopeTests.cs` 9건: 런타임 방출 어셈블리 두 개가 같은 wire id(`0x207EA610`)를 서로 다른 타입으로 등록, 교차 스코프 프레임 거부(`MSGPROT102`), 타입 소유 충돌(`MSGPROT101`)+상태 불변, 실패한 등록의 클레임 되돌림 후 재시도 성공, 스코프별 카탈로그·기본 카탈로그 불변, 생성기 방출문 대조, 지문 스코프 무관, `MSGPROT024`. 빌드 경고 0·오류 0, `--no-build` 테스트 net8.0/net9.0 실패 0·건너뜀 0.
- **문서** — [Feature-Spec](../02-Architecture/Feature-Spec.md) F16, [Public-API](../03-Reference/Public-API.md) "다중 프로토콜 스코프" 절 + `MSGPROT024`, README, `skills/messageprotocol/SKILL.md` 동기화.

## 2026-11-29 (9) (L 기능 · Wave 1 · MP-F08·F09 · 3.4.0)

- **컬렉션·널러블 멤버 타입(MP-F08, [ADR-0012](05-Decisions/ADR-0012-collection-member-types.md))** — `Dictionary<TKey,TValue>`·`HashSet<T>`·`T?`(값 타입 널러블)가 3.3.x 까지 `MSGPROT006` 으로 거부되던 표면이다. 와이어: dictionary/set = `int32 count`(`-1`=null) + 엔트리들, `T?` = 1바이트 태그(0=null/1=값). **결정적 순서가 계약**이다 — 키/요소를 오름차순으로 정렬해 엔트리 순서가 삽입 이력·런타임에 의존하지 않는다. 비교자는 `string` → `StringComparer.Ordinal`(culture 비교는 같은 데이터를 로캘별 다른 바이트로 만든다), 그 밖 → `Comparer<T>.Default`. 비교자 기준 동률인 서로 다른 두 키는 **쓰기에서 `InvalidOperationException`** 으로 거부한다(조용한 비결정성 차단). 읽기 중복 키는 **마지막 값 승리**, set 중복 요소는 합침. 키는 정렬 가능해야 하며 아니면 **`MSGPROT022`**(Error), 구체 `Dictionary<,>`·`HashSet<>` 만 지원하고 `IDictionary<,>`·`ISet<>`·`SortedDictionary<,>` 은 종전대로 `MSGPROT006`.
- **역직렬화 개수 상한** — `MessageBufferReader.DefaultMaxCollectionLength = 1_000_000` 과 `ReadCollectionLength()`. 새 컬렉션 경로는 **할당 전에** 접두사를 검증해 초과 시 `InvalidDataException`, 상한은 `new MessageBufferReader(buffer, maxNestingDepth, maxCollectionLength)` 로 리더 단위 조정. 기존 `T[]`·`List<T>` 경로는 종전 남은-버퍼 대조만 유지해 **동작 불변**(소급하면 기존 큰 컬렉션 프레임이 거부되는 파괴적 변경). 참조·널러블 키 null 은 `InvalidDataException`, 키·값 최소 와이어 합이 0 인 엔트리는 `MSGPROT021`.
- **varint 정수 인코딩(MP-F09, [ADR-0011](05-Decisions/ADR-0011-varint-integer-encoding.md))** — `[VarInt]`(`MessageProtocol.VarIntAttribute`)를 붙인 `int`/`uint`/`long`/`ulong` 멤버만 base-128 가변 길이로 기록한다. 부호 있는 값은 **ZigZag** 선기록(`-1`→`0x01`, `1`→`0x02`). 상한은 32비트 5바이트(마지막 바이트 하위 4비트)·64비트 10바이트(하위 1비트), 값 폭 초과 비트·마지막 허용 바이트의 계속 비트는 `InvalidDataException`, 절단은 `EndOfStreamException`. **미부여 멤버·미부여 메시지는 바이트 단위로 종전과 동일** 하므로 기존 프레임·지문·골든 불변. 지원 밖 타입(enum·`short`·`decimal`·`string`)에 붙이면 **`MSGPROT023`**.
- **계약 노출** — 지문 정규 문자열의 멤버 토큰 뒤 `:varint` 추가(옵트인 멤버만 — 기존 지문 불변), 컬렉션형 토큰 `dictionary`/`set`/`nullable`. 생성 타입에 `public const string WireLayout = "Name:Type:varint|fixed;…"` 를 방출하고 `MessageCatalog.GetWireLayout(uint)` 가 읽어 준다. `WireLayout`·`LayoutFingerprint` 는 생성 예약 이름이라 같은 이름의 사용자 멤버는 `MSGPROT020`(Error) — `WireLayout` 은 3.4.0 에서 새로 예약됐으므로 3.3.x 에서 컴파일되던 동명 멤버는 마이그레이션에서 리네임해야 한다. `MessageContract`·골든 스냅샷 스키마는 **불변** — 카탈로그 스키마 변경 없이 인코딩을 조회할 수 있게 했다.
- **생성기 버그 발견·수정** — `Nullable<T>` 지원이 `(int A, string B)?` 를 조용한 직렬화 대상으로 만들었다: 튜플 타입 심볼은 자기 튜플 문법의 소스 위치를 들고 있어 `IsSerializableObjectType` 의 in-source 검사를 통과하고, `Item1`/`Item2` 필드가 와이어 멤버가 됐다. `IsTupleType` 을 명시적으로 거부해 이름 없는 멤버가 와이어에 실리지 않게 했다. **마이그레이션(소스 호환 파괴)**: 비-널러블 튜플 멤버 `(int A, string B)` 는 3.3.x 에서 컴파일되고 `Item1`/`Item2` 로 조용히 직렬화됐지만, 3.4.0 부터 **`MSGPROT006`(Error)** 이다 — 튜플을 이름 있는 멤버로 펼쳐야 하고, 기존 프레임을 읽어야 하면 같은 순서로 선언한다. 널러블 튜플 `(int A, string B)?` 는 3.3.x 에서 `MSGPROT006` 이었고 3.4.0 개발 중에만 조용히 통과했으므로 배포된 프레임에는 영향이 없다.
- **테스트 437→482** — 신규 `CompositeMemberTests` 23건(리뷰 노트 N1·N2 되돌림 프로브 테스트 4건 포함) + `VarIntTests` 17건 + 진단 테스트 5건(`Test/MessageProtocol.Tests/CompositeFixtures.cs` 신규 픽스처 170~181) + 골든 카탈로그 12행 추가(52행, `scripts/update-contract-snapshot --update`, 기존 행 지문 불변). 기존 진단 테스트 3건은 `Dictionary<,>` 가 더 이상 "미지원 타입" 예가 아니게 되어 `object?` 로 교체했다.
- **문서** — `Feature-Spec` F3(지원 타입 표)·F4(`VarInt` 속성)·"추후 재검토" 표(두 항목을 구현됨으로)·**F14 컬렉션·널러블**·**F15 varint**, `Public-API`(멤버 타입·writer/reader varint·개수 상한·`GetWireLayout`·`WireLayout` 상수·진단 022/023), `ADR-0011`·`ADR-0012`, `README`, `skills/messageprotocol/SKILL.md`, 본 Changelog.
- **게이트** — `dotnet build MessageProtocol.sln -c Release` 경고 0·오류 0, `dotnet test Test/MessageProtocol.Tests/MessageProtocol.Tests.csproj -c Release --no-build` net8.0·net9.0 각각 **482 통과·실패 0·건너뜀 0**.

## 2026-11-29 (8) (라운드 5 · MP-ARCH-012·013·014 수렴 수정)

- **집합 해시가 재배선을 놓치던 문제(MP-ARCH-012)** — 지문의 `|constructions:` 토큰이 ClassId **집합**만 담아, 두 구성의 ClassId 를 맞바꾸면 집합이 그대로라 카탈로그·`Verify`·골든이 모두 통과하면서 모든 `(MessageId, ClassId)` 라우팅 의미가 바뀌었다. 정규 문자열을 `|constructions:<ClassId>:<구성 타입 표시>` 쌍(ClassId 오름차순)으로 바꾸고, `GenericConstruction` 의 충돌 표를 `SortedDictionary<uint, INamedTypeSymbol>` 로 바꿔 선언별 `GetConstructions` 가 (ClassId, 닫힌 구성) 쌍을 돌려주게 했다. 이제 재번호와 재배선이 모두 드리프트다. 구성 **타입 이름** 리네임도 지문을 바꾼다(와이어 동일 — 의도된 보수적 드리프트, ADR-0010 §3).
- **골든 재생성** — `scripts/update-contract-snapshot --update` 로 40행 중 3행 지문만 갱신: 120 ``GenericEnvelope`1`` `bf3e423f7c39860b`→`cebd7c6f1d876fcf`, 121 ``GenericDuo`2`` `59fea13d787674ea`→`2f217e9662c81970`, 3427352 ``AutoGenericEnvelope`1`` `8431ef18fc678814`→`89e1a0ef0cfda85c`. MessageId·ClassId·비제네릭 37행 불변.
- **게이트 이빨** — `LayoutFingerprintTests.construction_class_id_rewiring_alters_the_fingerprint` 추가: 같은 두 구성의 ClassId 1·2 를 2·1 로 맞바꾸면 지문이 달라진다. 되돌림 프로브: ClassId 만 출력하게 되돌리면 이 테스트와 `Snapshot_Matches_Golden_Contract_File` 이 둘 다 실패한다.
- **문서가 코드보다 넓던 주장 정정(MP-ARCH-013)** — 문서 3곳(`Feature-Spec` F11·`Public-API`·`ADR-0010`)의 “캐리어 어디에 붙었든” 을 “**같은 컴파일 단위**의 캐리어” 로 좁히고, 크로스 어셈블리 재번호는 선언 어셈블리 지문·DLL 을 바꾸지 않아 이 게이트가 잡지 못하며 런타임 `GetGenericClassId` 맵 대조가 필요하다고 명시했다. 실측: A 지문 `f7e77ffff5f01c96`·A.dll md5 `debf59a192df0cd6916ff18aea2c1768` 이 B 캐리어 ClassId 5→6 에서 불변이고 `GetGenericClassId<Envelope<Foo>>()` 만 5→6 으로 바뀌었다(2-어셈블리 프로브).
- **중첩 디스패치 프레임 절단이 구성 오류로 둔갑하던 회귀(MP-ARCH-014)** — 라운드 4 의 MP-ARCH-010 수정이 `populate` 의 `ArgumentException` 을 구성 오류로 승격했는데, 생성 populate 가 추상/타입 매개변수 멤버에서 호출하는 `DeserializeFromReader` 가 **짧은 헤더**를 `ArgumentException` 으로 던져 프레임 절단이 `InvalidOperationException` 으로 새어 나갔다. 와이어 내용 부족(빈 reader·짧은 id/제네릭 헤더)을 `InvalidDataException` 으로 재분류하고(루트 `byte[]` 빈 입력은 종전대로 진입 오류 `ArgumentException`), `TryDeserializeInto` 는 이를 `false` 로 남긴다. 프로브: `CommandEnvelope`·`SharedDispatchConcreteHost` 의 모든 절단 길이에서 예외 누출 0.
- **테스트** — `DeserializeIntoTests.TryDeserializeInto_Rejects_Truncation_Inside_Nested_Dispatch_As_A_Frame`(두 픽스처 전 길이 스윕), `DeserializeFromReader_Classifies_A_Short_Header_As_A_Bad_Frame`, `DispatchTests.too_short_id_data_throws` 기대값 `InvalidDataException` 으로 변경. 434→**437**. 되돌림 프로브 3건: (1) constructions 타입 제거 → 012 테스트·골든 실패, (2) 와이어 절단을 `ArgumentException` 으로 복구 → 014 테스트 2건 실패, (3) 크로스 어셈블리 캐리어 재번호 → 지문·DLL 불변(문서 주장 검증).
- **문서** — `Feature-Spec` F11(지문 규격·카탈로그 범위·범위 한계)·F12(실패 계약·측정 19건), `Public-API`(지문·`TryDeserializeInto`·`DeserializeFromReader`·진입 분류), `ADR-0010` §2/§3 + 크로스 컴파일 한계 절, `README`, `skills/messageprotocol/SKILL.md`, 본 Changelog.
- **게이트** — `dotnet build MessageProtocol.sln -c Release` 경고 0·오류 0, `dotnet test MessageProtocol.sln -c Release --no-build` net8.0·net9.0 각각 437 통과·실패 0·건너뜀 0.

## 2026-11-29 (7) (라운드 4 · MP-ARCH-008·010 수정)

- **제네릭 구성 ClassId 가 레이아웃 지문 밖이던 문제(MP-ARCH-008)** — 카탈로그 행의 ClassId 는 정의를 열린 정의로 조회해 항상 0 이고 지문 정규 문자열에도 ClassId 가 없어서, `[GenericMessage(ClassId=1→7)]` 처럼 재번호해도 카탈로그·`Verify`·골든이 조용히 통과했다. 그 조합은 `(MessageId, ClassId)` 라우팅 키가 상대 피어와 어긋나 프레임이 배달되지 않는다. 지문을 **비파괴적으로** 확장했다: 등록되는 구성이 있는 제네릭 선언의 루트 섹션에 종류 키워드 뒤 `|constructions:<ClassId,…>`(오름차순, 선언부·별도 캐리어 어디에 붙은 `[GenericMessage]` 든 그 선언으로 등록되는 것 전체)를 넣는다. `GenericConstruction.CollectConstructionConflicts` 가 이미 판정한 등록 가능 구성에서 집합을 모아 `MessageCodeGenerator` → `TryEmit` → `Define.Emit` → `LayoutFingerprint.Compute` 로 넘긴다. 행 키는 종전대로 MessageId 하나다.
- **골든 재생성** — `scripts/update-contract-snapshot --update` 로 40행 중 3행 지문만 갱신: 120 ``GenericEnvelope`1`` `c2a9d0fb2ec69d68`→`bf3e423f7c39860b`, 121 ``GenericDuo`2`` `b75799f4e5a3dc7f`→`59fea13d787674ea`, 3427352 ``AutoGenericEnvelope`1`` `e67a7d41a677e77b`→`8431ef18fc678814`. 제네릭이 아닌 37행·MessageId·ClassId 는 불변.
- **게이트 이빨 확인** — `LayoutFingerprintTests.construction_class_id_renumbering_alters_the_fingerprint` 1건 추가: 같은 페이로드에서 선언 속성 재번호(1→7)와 **캐리어** 속성 재번호(3→9)가 각각 지문을 바꾼다(캐리어 수집까지 고정). 되돌림 프로브: `LayoutFingerprint` 의 constructions 블록을 제거하면 이 테스트와 `MessageCatalogTests.Snapshot_Matches_Golden_Contract_File` 이 **둘 다** 실패하고, 복구하면 통과한다.
- **populate 델리게이트 예외가 프레임 거부로 오인되던 문제(MP-ARCH-010)** — `TryDeserializeInto` 의 `IsFrameRejection` 이 `ArgumentException` 을 프레임 거부로 취급해서, 손수 `RegisterPopulate` 델리게이트의 `ArgumentException`(구성 결함)이 `false` 로 삼켜지고 유효 프레임이 조용히 버려졌다. `populate!` 호출 구간만 분리 try 로 감싸 `ArgumentException` 을 `InvalidOperationException("populate delegate for '<타입>' failed: <원문>", 원예외)` 로 드러낸다. `false` 는 프레임 거부 전용이라는 기존 계약(`Public-API`)과 이제 코드가 일치한다. 빈 프레임 가드의 `ArgumentException` 은 구간 밖이라 종전대로 `false` 다.
- **테스트·문서** — `DeserializeIntoTests.TryDeserializeInto_Reports_A_Throwing_Populate_Delegate_As_A_Configuration_Error` 추가(총 16→17건). 되돌림 프로브: 분리 try 를 지우면 이 테스트만 실패. `Public-API`·`Feature-Spec` F11/F12·`ADR-0010` §2/§3·`README`·`skills/messageprotocol/SKILL.md` 동기화.
- **게이트** — 빌드 경고 0·오류 0, 테스트 434(net8.0·net9.0 각각, 실패 0·건너뜀 0). 코드 6파일 + 테스트 3파일 + 골든 1파일 + 문서 6파일.

## 2026-11-29 (6) (라운드 3 · 리뷰 NOTE 해소)

- **카탈로그 제약 문서화(NOTE-1)** — 서로 다른 두 제네릭 선언이 같은 MessageId 를 쓰는 조합은 생성기가 진단하지 않고, 카탈로그는 MessageId 를 키로 쓰므로 한 행만 남는다(먼저 등록한 정의가 승자, 모듈 초기화 실행 순서 의존). 그 정의의 프레임도 `MessageFrame.FormatDump` 가 행이 가리키는 정의 이름으로 인쇄한다. 이번 라운드는 **비파괴 원칙**에 따라 동작을 바꾸지 않았다 — 생성기 가드(`MSGPROT014` 승격)는 지금 컴파일되는 조합(같은 MessageId·다른 ClassId)을 빌드 실패로 만드는 파괴적 변경이므로 별도 ADR 결정 사항으로 기록만 했다. `Feature-Spec` F11 새 행·`Public-API`·`ADR-0010` §6·`README`·`skills/messageprotocol/SKILL.md` 에 명시.
- **"구성 등록이 있는" 한정어(NOTE-3)** — 카탈로그 전 문서에서 "제네릭 메시지는 open 정의 1행" 을 "**구성 등록이 있는** 제네릭 메시지는 open 정의 1행" 으로 정확화했다(구성 선언이 없는 `UnregisteredGeneric<T>` 는 행이 없다). 근거는 `MessageCatalog` 코드 주석의 "the construction registration publishes it".
- **죽은 internal 메서드 삭제(NOTE-2)** — `MessageSerializer.TryGetRegisteredGenericType` 은 호출자 0(2026-11-29 (4) 의 덤프 폴백이 `TryGetRegisteredType` 으로 대체)이라 삭제했다. 같은 파일의 `IsMessageIdRegistered` 도 호출자 0이지만 2026-11-29 (1) 이전부터 있던 기존 사항이라 이번 범위에서 손대지 않았다.
- **정의 행 롤백 제거(NOTE-4)** — `RegisterGenericConstruction<T>` 의 실패 경로가 `_registeredMessageIds.TryRemove(messageId, out _)` 로 정의 행을 지우던 것을 제거했다. 그 행은 호출 단위가 아니라 선언 단위 상태라(같은 선언의 다른 구성이 이미 발행했을 수 있다) 실패한 등록이 지우면 다른 구성이 의존하는 행이 사라진다. 변경은 (5) 항목의 "실패 시 롤백" 서술을 대체한다 — 순수 경합 창이라 결정적 테스트는 불가하고 코드 경로로만 확인했다.
- **게이트** — 빌드 경고 0·오류 0, 테스트 432(net8.0·net9.0 각각, 실패 0·건너뜀 0) 유지. 코드 변경 2파일 + 문서 6파일.

## 2026-11-29 (5) (라운드 3 · MP-ARCH-006·007 수정)

- **`RegisterPopulate` 가 델리게이트 등록에 지워지던 문제(MP-ARCH-006)** — `MessageSerializer` 의 Prefill 회복 블록이 `SerializerCache<T>.Populate = populate;` 로 써서, populate 를 **먼저** 등록한 손수 구현 타입이 `RegisterHasIdMessage`/`RegisterNonIdMessage` 를 나중에 거치면 populate 가 `null` 로 덮였다(반대 순서만 동작). `populate ?? SerializerCache<T>.Populate` 로 고쳐 두 등록 API 가 순서 무관해졌다. `DeserializeIntoTests` 에 양방향 순서 테스트 2건(`RegisterPopulate_Before_Delegate_Registration_Keeps_The_Registered_Populate`·`Delegate_Registration_Before_RegisterPopulate_Keeps_The_Registered_Populate`) 추가 — 되돌리면 전자만 실패한다.
- **제네릭 메시지가 카탈로그·드리프트 게이트 밖에 있던 문제(MP-ARCH-007)** — `RegisterGenericConstruction<T>` 이 `_registeredMessageIds` 를 채우지 않아 open 정의(``GenericEnvelope`1`` 등)가 `Contains`/`GetTypeName`/`Snapshot` 에서 사라졌고, 그 레이아웃 드리프트는 조용히 통과했다. 정의 타입을 `TryAdd` 로 등록하고 실패 시 롤백하게 했다 → 제네릭 메시지는 **정의 1행**(`ClassId` 0)으로 계약이 되고, 닫힌 구성은 같은 MessageId 를 공유하므로 행을 더하지 않는다(ClassId 는 와이어에만). `MessageContract.ClassId`·`MessageCatalog`·`MessageFrame.ResolveTypeName`(중복 폴백 제거) 문서/코드 동기화, `MessageCatalogTests.A_Generic_Message_Definition_Is_One_Declared_Contract_For_All_Constructions` 추가. `Dump_Explains_AGeneric_Frame_Construction_And_A_Broken_Frame` 는 이제 `(not a declared contract)` 를 기대하지 않고 정의 타입 이름을 기대한다.
- **골든 37 → 40** — `scripts/update-contract-snapshot --update` 만으로 갱신(추가 3행, 기존 행 불변): 120 ``GenericEnvelope`1`` `c2a9d0fb2ec69d68`, 121 ``GenericDuo`2`` `b75799f4e5a3dc7f`, 3427352 ``AutoGenericEnvelope`1`` `e67a7d41a677e77b`. `[GenericMessage]` 가 없는 ``UnregisteredGeneric`1`` 은 종전대로 제외. 이빨 확인: ① 등록 `TryAdd` 를 지우면 골든 테스트가 세 행을 "not registered in this process" 로 잡고 새 카탈로그 테스트가 실패, ② ``GenericEnvelope<T>`` 에 멤버를 잠시 추가하면 `MessageId 0x00000078 LayoutFingerprint expected 'c2a9d0fb2ec69d68' but was '91a00da457a224ff'` 로 실패(수정 전에는 이 변화가 보이지 않았다).
- **문서** — `Public-API`·`Feature-Spec` F11/F12·`ADR-0010` §6·`README`·`skills/messageprotocol/SKILL.md` 에 제네릭 정의 행 규칙과 `RegisterPopulate` 순서 무관성을 명시(SDK 스킬은 공개 동작 변경 트리거).
- **테스트** — 429 → **432**(net8.0·net9.0 각각, 실패 0·건너뜀 0), 빌드 경고 0·오류 0.

## 2026-11-29 (4) (라운드 2 · 리뷰 지적 해소 — F01/F02/F05 문서·계약 정합)

- **카탈로그 = 선언된 계약 한정(F01-1·F01-3)** — `MessageCatalog` 클래스 요약·`Snapshot()` 요약·`Public-API` 를 "지문 상수를 가진 생성 타입만" 으로 한정했다. 런타임 `RegisterType` 손수 타입과 닫힌 제네릭 구성은 디스패치만 되고 카탈로그·`Verify` 대상이 아니다(ADR-0010 §6 이 이미 정한 의도, **ADR 개정 없음**). 생성 계약과 손수 등록이 함께 등록된 프로세스에서 둘이 섞이지 않음을 `A_HandWritten_Runtime_Registration_Dispatches_But_Stays_Out_Of_The_Catalog` 가 고정한다.
- **`Verify` 중복 id(F01-4)** — `expected` 에 같은 MessageId 가 두 번 있으면 조용한 last-wins 대신 `MessageId 0x… appears more than once in the expected snapshot; …` 오류 줄을 낸다. `expected` 가 선언 계약의 권위라는 점을 XML 문서·`Public-API`·`Feature-Spec` 에 명시. `Verify_Reports_ADuplicate_MessageId_In_The_Expected_Snapshot` 가 고정.
- **지문 정규 문자열 표기(F01-2)** — `Feature-Spec` F11 의 "이름:타입:컬렉션형:제네릭인자" 에서 멤버 이름을 지웠다. ADR-0010 §3 과 `LayoutFingerprint` 코드 모두 멤버 이름을 넣지 않는다(이름은 와이어 값이 아니다).
- **재사용 의미론(F02-1·F02-2)** — `Public-API`·`Feature-Spec` 에 "와이어에 없는 멤버는 이전 값 유지"를 명시(`[MessageIgnore]`·비와이어 프로퍼티)하고 `Reuse_Keeps_A_NonWire_Member_That_The_Wire_Cannot_Carry` 로 고정. `TryDeserializeInto` 계약을 정확화: 프레임 거부만 `false`, 구성 오류(`target` null → `ArgumentNullException`, populate 미등록 → `InvalidOperationException`)는 예외 — `TryDeserializeInto_Throws_For_Configuration_Errors_And_Returns_False_Only_For_Bad_Frames` 가 고정.
- **`RegisterPopulate`(F02-3)** — `Feature-Spec` F12 에서 "`SerializerCache<T>` 정적 생성자의 리플렉션 대체 경로도 `Populate` 를 채운다"는 사실과 다른 서술을 삭제했다. 그 경로는 Serialize·Deserialize·MessageId 만 채운다 — 손수 구현 타입은 `RegisterPopulate` 를 직접 호출해야 한다(`RegisterPopulate_Makes_A_HandWritten_Type_Reusable`, `RegisterPopulate_Rejects_ADifferent_Delegate_For_The_Same_Type`).
- **`TryValidate`(F05-1)** — `MessageFrame.TryValidate` 의 죽은 분기(`PayloadOffset + PayloadLength != frame.Length` 는 정의상 항상 거짓)를 삭제하고 `TryPeek` 위임으로 단일화했다. 두 API 의 존재 이유(헤더가 필요한가)를 XML remark 에 명시. `Public-API`·`Feature-Spec`·이 파일에서 "payload 길이 정합" 을 삭제했다.
- **덤프 등록 폴백(F05-3)** — `FormatDump` 가 카탈로그 조회에 실패하면 등록 테이블(손수 타입·닫힌 제네릭 구성)로 폴백해 타입 이름 + `(not a declared contract)` 를 찍고, 그 뒤에야 `(unregistered)` 로 떨어진다. `MessageSerializer.TryGetRegisteredGenericType`(internal)을 추가하고 `Dump_Names_A_Dispatch_Only_Registration_As_Not_A_Declared_Contract`·`Dump_Explains_AGeneric_Frame_Construction_And_A_Broken_Frame` 가 고정한다.
- **`FormatDump` hex 주의(F05-4)** — hex 미리보기가 payload 원문이라는 점과 외부 공유 전 민감 값 검토를 `Public-API`·`Feature-Spec` 에 명시.
- **문서 오타(X-3)** — 2026-11-29 (2) 항목의 `SerializerPrefill` → `SerializerCachePrefill`.
- **테스트** — 421 → **429**(net8.0·net9.0 각각, 실패 0·건너뜀 0). 이빨 확인(각각 되돌리고 해당 테스트 실패 확인 후 복구): `Verify` 의 중복 id 검출을 지우면 1건 실패, `ResolveTypeName` 의 등록 테이블 폴백을 지우면 2건 실패, `TryValidate` 에 payload 길이 불변식을 다시 넣으면 1건 실패.

## 2026-11-29 (3) (라운드 2 · F05 프레임 판독·비예외 검증·덤프)

- **신규 공개 표면** — `FrameHeader`(readonly record struct)·`MessageFrame.TryPeek/TryValidate/FormatDump`(`Source/MessageProtocol.Core/Diagnostics/MessageFrame.cs`), `MessageWireFormat.TryReadKind/TryReadCategory/TryReadMessageId/TryReadClassId/TryReadHeader/TryDecodeKind`. 와이어 포맷·기존 시그니처 불변 — 전부 읽기 전용 진단이다.
- **규칙 복제 방지** — 헤더 해독은 `MessageWireFormat.TryReadHeader` 한 곳에 있고, `MessageFrame` 과 object 디스패치 라우팅(`ReadMessageIdFromHeader`, generic ClassId 판독 2곳)이 같은 해독기를 쓴다. 디스패치의 손수 조립(`data[1] << 16 | …`)이 사라졌다. NonId 경계 판정은 종전대로 `HasEmbeddedMessageId` 하나를 양쪽이 공유한다.
- **검증 경계** — `TryValidate` 는 대상 타입 없이 판정 가능한 것만 본다(헤더 존재·정의된 flag 니블·종류별 헤더 완비). payload 길이는 별도 불변식이 아니다 — 프레임이 담은 만큼이 길이이고, 길이를 제약하는 규칙은 대상 타입에 속한다. 타입 대조(KI-5)와 payload 규칙(KI-36)은 대상 타입이 필요하므로 `Deserialize` 계열에 남는다 — 문서에 명시.
- **덤프** — 2줄 고정 포맷. 카테고리는 숫자로 찍는다(`MessageCategory.CategoryMask` 가 0x0F 별칭이라 `ToString()` 이 `Category15` 대신 `CategoryMask` 를 낼 수 있음 — 테스트가 골든으로 고정). 미등록 MessageId 는 `(unregistered)` 로 숫자만 남기고, 제네릭은 `classId` 세그먼트가 붙는다. 등록 테이블 폴백과 `(not a declared contract)` 표기는 2026-11-29 (4) 에서 추가했다.
- **테스트** — 406 → **421**(net8.0·net9.0 각각, 실패 0·건너뜀 0): `Frames/MessageFrameTests.cs` 10건(15케이스). 깨진 입력 100케이스 무작위 + 실제 프레임의 모든 잘림 길이에서 예외 0. 이빨 확인: `TryPeek` 이 해독한 `headerSize` 를 무시하게 되돌리면 6건 실패, 복구 후 전건 통과.
- **생성기 영향 없음** — `Source/Shared/MessageWireFormat.cs` 는 생성기에도 링크되지만 추가된 멤버는 생성기가 쓰지 않는다(빌드 경고 0 유지, Roslyn 4.3/netstandard2.0 컴파일 확인).

## 2026-11-29 (2) (라운드 2 · F02 기존 인스턴스 역직렬화)

- **신규 공개 API** — `MessageBufferReader.DeserializeInto<T>(T)` 확장, `MessageSerializer.TryDeserializeInto<T>(ref MessageBufferReader, T, out string?)`, `MessageSerializer.RegisterPopulate<T>(TypedPopulateRefAction<T>)`, `SerializerCachePrefill` 계열의 `TypedPopulateRefAction<T>(ref MessageBufferReader, T)` (`Source/MessageProtocol.Core/Serialize/MessageSerializer.DeserializeInto.cs`, `MessageSerializer.Cache.cs`). 기존 공개 시그니처·와이어 포맷·프레임 레이아웃 불변(ADR-0006 동결 유지) — 재사용은 이미 쓰던 읽기 순서를 그대로 소비한다.
- **가드 재사용** — 생성기는 헤더 검증(타입 불일치·제네릭 ClassId)을 `__ReadPayloadHeader_<suffix>` 로 뽑아 `Deserialize` 와 재사용 경로가 **같은 메서드**를 호출한다(복제 없음). NonId 잔여 바이트 검사(KI-5)도 타입 진입점과 같은 규칙·문구를 쓴다. 그래서 재사용 경로가 별도 검증을 갖지 않는다.
- **의미론** — 완전 덮어쓰기(와이어가 `null` 인 참조형 멤버는 `null`, 이전 값 잔존 0), 기존 `List<T>` 인스턴스는 `Clear()` 후 재사용(인스턴스 동일·재할당 0), 배열·비`List` 구현은 교체, 중첩 객체는 항상 새 인스턴스. 거부는 롤백이 아니다(헤더 거부 → target 불변, 페이로드 중간 실패 → 부분 반영, 리더는 진행되지 않음) — `Feature-Spec` F12·`Public-API` 에 계약으로 명시.
- **생성기** — `MessageSerializeCodeEmitter.Member.cs` 의 List 판독 3개 분기가 `member as List<T>` 로 기존 인스턴스를 먼저 시도하고, 없을 때만 새로 만든다. `RegisterPopulate` 호출을 모듈 이니셜라이저에 1줄 추가(참조형 루트만). `SerializerCache<T>.Populate` 는 `Deserialize<T>` 경로에 영향이 없다(핫 경로의 분기는 델리게이트 null 검사 1회, 대상 할당 0 유지).
- **테스트** — 396 → **406**(net8.0·net9.0 각각, 실패 0·건너뜀 0): `Reuse/DeserializeIntoTests.cs` 10건 + 골든 스냅샷 1계약 추가(PoolReuseMessage, 36 → 37). 이빨 확인: `Clear()` 재사용 분기를 `new List<T>` 로 되돌리면 `Reuse_Clears_And_Refills_An_Existing_List_Instance`·`Reuse_Allocates_No_New_Root_Instance` 2건만 실패(두 TFM 동일).
- **제약** — 닫힌 제네릭 구성은 `[ModuleInitializer]` 를 방출하지 않아 populate 델리게이트가 없다 → `DeserializeInto` 가 타입 이름을 담은 `InvalidOperationException`(`Deserialize<T>` 는 종전대로 동작). 손수 구현 타입은 `RegisterPopulate` 를 직접 불러야 재사용이 된다. 값 타입 루트는 재사용 대상이 아니다. 세 가지 모두 테스트/문서로 고정.

## 2026-11-29 (1) (라운드 2 · F01 프로토콜 계약 카탈로그 + 레이아웃 드리프트 검사)

- **신규 공개 표면** — `MessageContract`(readonly record struct: MessageId·ClassId·Kind·Category·TypeName·LayoutFingerprint)와 `MessageCatalog.Snapshot()/Contains()/GetTypeName()/Verify()` (`Source/MessageProtocol.Core/Contracts/`). 전부 `MessageSerializer` 등록 테이블에서 답한다(단일 소스, 별도 표 없음). 기존 공개 API 시그니처·와이어 포맷 불변. Naive `readonly record struct` 를 netstandard2.1/net6.0 에서 컴파일하기 위한 `IsExternalInit` 폴리필 추가(`Source/MessageProtocol.Core/Compat/`).
- **레이아웃 지문** — 생성기가 타입별 `public const string LayoutFingerprint = "<16 hex>";` 방출(`Generate/LayoutFingerprint.cs`, `MessageSerializeCodeEmitter.Define.cs`). 정규 문자열(종류 키워드 + 와이어 순서 멤버의 타입/컬렉션형/제네릭인자 + 도달 그래프 섹션) → SHA-256 앞 8바이트. **멤버 이름은 넣지 않는다** — “속성 이름만 바뀌는 리팩터링은 지문 불변” 불변 조건과 멤버 순서·타입·필드 추가/삭제가 지문을 바꾼다는 요구를 동시에 만족시키기 위한 해석이며, 그 선택 자체를 테스트로 고정했다. 근거·규격·잔여 위험: [ADR-0010](05-Decisions/ADR-0010-Layout-Fingerprint.md).
- **드리프트 게이트** — `Test/MessageProtocol.Tests/Contracts/message-catalog.json` 골든(현재 36 계약) + 테스트 5개. 불일치 메시지는 MessageId·필드를 명시하고 갱신 명령을 안내한다. 갱신은 `scripts/update-contract-snapshot --update`(콘솔 `Test/MessageProtocol.ContractSnapshot`; 테스트 어셈블리를 `--assembly` 로 로드하고 `NetStandardFixtures`까지 모듈 초기화해 실행 순서 의존을 제거). 카탈로그는 **선언된 계약만**(생성 `[Message]` 타입 = 지문 상수 보유) 담고 런타임 `RegisterType` 손수 타입·NonId 는 제외한다 — 그 규칙이 없으면 DispatchTests 를 먼저 실행했는지에 따라 골든 비교가 갈렸다(실측 실패 4건, 수정 후 두 TFM 안정).
- **생성기 예약 이름** — `LayoutFingerprint` 를 `GeneratedMemberNameCollisions` 예약 목록에 추가(MessageId 와 같은 집합). 파생 타입은 `new` 수정자로 재방출해 CS0108 을 피한다.
- **테스트** — 388 → **396**(net8.0·net9.0 각각, 실패 0·건너뜀 0): 카탈로그 5 + 지문 3(불변·변화·중첩 전파). 이빨 확인 2회: (a) 지문 계산을 이름 정렬 순서로 바꾸면 골든 테스트가 `MessageId 0x20000068 LayoutFingerprint expected '780219066828d2a4' but was 'ab0a98f1165b5669'` 식으로 실패, (b) 멤버 이름을 정규 문자열에 다시 넣으면 `wire_identical_refactors_keep_the_fingerprint` 만 실패.
- **빌드 경고 0 달성** — 기존 8건(테스트 4건 × 2 TFM)을 수정: `DeserializerFuzzTests` 의 `List<string?>`/`string?[]` → `null!`(CS8619 2건), `EdgeValueRoundTripTests.CharStringPatterns` 를 `TheoryData<char,string>` 로(xUnit1040), `SerializerCacheTests` 의 `Task.WaitAll` → `await Task.WhenAll`(xUnit1031, async 테스트로 전환). 억제·NoWarn 추가 없음.
- **알려진 도구 한계** — `dotnet test --no-build` 는 스냅샷 갱신 직후 **이전 바이너리 복사본** 을 읽어 거짓 실패한다(골든은 `PreserveNewest` 로 출력 폴더에 복사). 갱신 뒤에는 먼저 빌드한다.
- pi-lens 단일 파일 분석이 `Contracts/MessageContract.cs` 에 CS0518/CS0103 을 보고하지만 오탐이다 — 프로젝트 컨텍스트 없이 파일만 보며 `Compat/IsExternalInit.cs` 를 못 본다. 권위 게이트 `dotnet build MessageProtocol.sln -c Release` = 경고 0·오류 0.

## 2026-11-28 (1) (Round 1 감사 개선 — NonId 프레임 경계·0바이트 원소·Ordinal·global::)

- **MP-SEC-001(Medium) 해결** — NonId 타입은 와이어에 정체성이 없어(헤더 `0x10`, id `0x10000000`) 더 긴 NonId 페이로드를 더 짧은 타입으로 읽으면 남은 바이트가 조용히 버려졌다. 프레임 경계를 아는 진입로(생성 `Deserialize(byte[])`, `MessageSerializer.Deserialize<T>(byte[]|Span|Memory)`, `DeserializeExact<T>`)가 잔여 바이트를 `InvalidDataException` 으로 거부한다(`Deserialize<T>(ref MessageBufferReader)` 는 호출자가 경계를 소유하므로 관대함 유지, Id 프레임 trailing 허용 불변). 와이어 포맷·프레임 레이아웃·MessageId 의미 불변. 회귀 테스트 4개(`NonIdFrameBoundaryTests`), 이빨 확인: 세 진입로 수정을 되돌리면 `whole_frame_entries_reject_a_longer_nonid_payload` 실패. 같은 길이 NonId 타입 간 혼동은 원리적으로 검출 불가(와이어에 바이트 추가 = 파괴적)이므로 KI-5 에 계약으로 고정. 후속(리뷰 지적 1): 가드가 캐시 플래그 `HasId`(타입이 `public static uint MessageId` 를 노출한다는 뜻)에 결합돼 있어, 생성기와 같은 모양을 손으로 선언한 NonId 타입에서는 꺼지던 구멍을 프레임 헤더 판정(`MessageWireFormat.HasEmbeddedMessageId`)으로 고쳤다 — 회귀 테스트 `hand_written_nonid_type_with_message_id_keeps_the_whole_frame_guard`(Span·Memory 진입로 `InvalidDataException`, `DeserializeExact<T>` 는 schema-drift 가 아닌 NonId 문구), 이빨 확인: 헤더 판정을 `HasId` 로 되돌리면 수정 전 실측대로 8바이트 프레임이 수락되어 실패.
- **MP-ARCH-001(S1) 해결** — `GetMinimumElementWireSize` 의 `Math.Max(1, sum)` 클램프가 0바이트 원소 타입(와이어 멤버 없는 `struct`)의 정상 프레임을 **전부** 거부했다(재현: 8바이트 프레임 `20-69-5F-27-01-00-00-00` → `EndOfStreamException: Collection length prefix exceeds the remaining buffer.`). 하한을 실제 값 0 으로 두고, 하한이 0 인 원소 타입 컬렉션은 생성 시 신규 **`MSGPROT021`(Error)** 로 거부한다(생성 거부가 사용자에게 즉시 드러나고 가드 정직성이 유지된다). 회귀 테스트 `MSGPROT021_zero_wire_element_collections_are_rejected_at_generation`, 이빨 확인: 클램프를 되돌리면 진단이 사라져 실패.
- **MP-ARCH-002(S1) 해결** — Feature-Spec F3 의 "최종 1 클램프" 서술과 KI-48 의 "하한만 쓰므로 정상 프레임은 절대 거부되지 않는다" 단정이 위 재현으로 반증되어 스펙·KI 를 코드에 맞췄다(0바이트 원소 타입은 생성 거부, 비영(非零)·비클램프 하한은 종전과 동일).
- **MP-ARCH-003(S2) 해결** — `SerializationGraph.TryGetCollectionElementType` 의 culture-sensitive `StartsWith` 2곳을 `StringComparison.Ordinal` 로 바꾸고 `ConstructedFrom.Arity == 1` 을 요구해, `System.Collections.Generic.List<T,U>` 같은 동명 타입이 BCL `List<T>` 로 오분류되지 않게 했다. 회귀 테스트 `collection_classification_is_arity_blind_so_a_two_parameter_List_in_the_bcl_namespace_is_not_a_collection`, 이빨 확인(arity 축에 한함): arity 가드를 빼면 `CS0029`. (culture 축은 U+00AD 를 Roslyn 이 식별자에서 제거해 결정적 픽스처를 만들 수 없어 소스 수준에서 고정 — 사유를 커밋 본문·round-1 summary 에 기록.)
- **MP-ARCH-004(S2) 해결** — 생성 코드가 기반 클래스·인터페이스·제네릭 제약을 `ToDisplayString()`(namespace-qualified, `global::` 없음)으로 재선언해 소비 측에 동명 타입이 있으면 `CS0426`/`CS0265` 로 깨졌다. 세 지점을 `SymbolDisplayFormat.FullyQualifiedFormat` 로 바꿨다. 회귀 테스트 2개(`cross_assembly_base_and_interface_references_are_emitted_with_global_qualification`, `cross_assembly_generic_constraint_is_emitted_with_global_qualification`), 이빨 확인: 되돌리면 `CS0426`·`CS0265`.
- 테스트 379 → **388**(net8.0·net9.0 각각, 실패 0). 빌드 경고는 `main` 클린 빌드와 동일한 기존 8건(테스트 파일 4건 × 2 TFM)으로 신규 경고 0 — 감사 기준선의 "경고 0"은 증분 빌드 산물이었다.
- **MP-PERF-001(P3)·MP-ARCH-005(S3) 은 조치하지 않음** — 원장 지시대로 기록만(record-only) 했고, 이 절의 "해결"은 수정 대상 5건에 한한다.
## 2026-11-11 (1) (독립 재감사 — 진입 계약 통일·빌드 순서)

- KI-56 해결: 생성 `Deserialize(byte[])` 가 빈 입력에서 `EndOfStreamException` 을 내던 것을 `ArgumentException` 으로 통일해 라이브러리 진입점과 같은 분류 계약을 지키게 했다. 회귀 테스트 3개(`EntryContractTests`), 이빨 확인 완료. 테스트 370→379(호스트 형태 이론 4 + 진입 계약 3 + 빌드 계약 2).
- KI-55 해결: 병렬 빌드에서 생성기 DLL 이 소비 프로젝트의 `Csc` 보다 늦게 만들어지던 경쟁을 `Source/Directory.Build.targets` 의 `Source/` 소비 프로젝트 직렬 선행 빌드 타깃으로 제거했다(재진입 전역 속성 누수는 `RemoveProperties`, 디자인타임은 `DesignTimeBuild` 가드). `dotnet build -t:Rebuild` 는 게이트가 아니다 — 16:15 측정 3회 중 1회 `CS0006` 실패, 18:09(`d23ce92`) 재측정 4회 전부 오류 0(`artifacts/gates/rebuild-runs.log`). 게이트에서 재시도를 제거해 단발 성공만 인정한다.
- KI-55 최초 기록: 병렬 `dotnet build -t:Rebuild` 가 생성기 analyzer DLL 부재로 간헐 `CS0006` 실패(수정 전 3회 중 1회). `.sln` 에 소비 프로젝트 → 생성기 `ProjectDependencies` 를 선언해 빈도를 11회 중 1회로 줄였고, 남은 경쟁은 `-m:1` 회피와 함께 문서화했다.
- 이상한 컨테이닝 타입 형태(`static partial class`·`partial record struct`·`readonly partial struct`)에서 중첩 메시지가 생성·컴파일되는지 고정하는 `[Theory]` 4케이스 추가(생성 래퍼가 `static`/`readonly`/`ref` 수식어를 재방출하지 않아도 C# 규칙상 유효함을 4형태 실측 확인 — 재감사의 차단 후보 지적 1번을 컴파일로 반증). 소비자 예외 표(`skills/messageprotocol/SKILL.md`)에 빈 버퍼 분류를 추가.
- 게이트 영수증을 손으로 쓰지 않고 `artifacts/gates/capture.sh` 로 생성하도록 바꿨다(명령 에코·exit 코드·시도별 exit 코드 기록).

## 2026-11-10 (8) (상용 서버 하드닝 — 최종 판정 CLEAN·게이트 영수증)

- 최종 누적 리뷰를 소스·테스트 마지막 리비전 `2ef74c7`(`a9f343d..2ef74c7`, 39 files +2378/−79)으로 재실행해 **판정줄 `CLEAN`, 12칸 전부 CLEAN, MAJOR 0** 을 받고 원문을 `artifacts/review/final-cumulative.md` 에 저장(1차 리비전 원문은 `final-cumulative-d80a329.md`). 이후 독립 재감사에서 이 판정은 `1c8f489` 누적 판정(`artifacts/review/final-cumulative-1c8f489.md`)으로 대체됐다 — 근거 파일은 리비전별로 `final-cumulative-<rev>.md` 로 보존한다.
- 게이트 영수증 `artifacts/gates/run.log` 신설: 같은 리비전에서 `dotnet build -t:Rebuild`(오류 0·경고 8)·`dotnet test`(net8.0·net9.0 각 370/370)·Sandbox(exit 0)·`git status`·`git diff --stat` 원문을 보관.
- Roslyn 하네스 2곳이 버리던 생성기 진단을 단언하게 보강(생성기 오류 0·생성 컴파일 오류 0·`AD0001` 부재) — 생성기가 죽어도 텍스트 단언이 다른 이유로 통과하던 구멍.
- 하드닝 기록 문서의 검토 리비전·파일 증분·경고 수를 실제 리비전 값으로 확정.

## 2026-11-10 (7) (상용 서버 하드닝 — 리뷰 기록·잔존 정리)

- 리뷰 기록 문서 신설: [[../04-Improvements/Commercial-Server-Hardening-Review|Commercial Server Hardening Review (2026-11-10)]] — 영역(Core·패키징·CodeGenerator·방출 생성 코드) × 차원(구조·보안·속도) 12칸 최종 CLEAN 표, 라운드 기록, 실사용 장애 시나리오 9행, 잔존·미검증 목록, 게이트 결과.
- `Commercial-Readiness-Review` 에 3.2.1 재검토 절 추가(KI-44~54 요약 + ADR-0006·KI-34 잔존 명시 + §4 Unity 확인 항목 보강).
- 테스트 수 증거 정합: KI-51 = 3개(352→362), KI-52 = 7개(352→362), 이 문서 (5) = 10개(352→362), (6) = 8개(362→370).
- `.gitignore` 를 세션 시작 상태로 되돌림(도구가 자동 추가한 `.pi/teams/` 규칙은 재포함이 성립하지 않아 로컬 `.git/info/exclude` 로 이동).

## 2026-11-10 (6) (상용 서버 하드닝 — KI-53·54: 제네릭 ClassId 검증·수신 측 등록)

- **KI-53 해결** — 제네릭 판독이 ClassId 3바이트를 검증 없이 버려, 직접 제네릭 진입·그래프 밖 위임에서 같은 선언의 **다른 구성** 프레임이 조용히 재해석되던 KI-5 계열 사각지대. 등록된 ClassId 와 비교해 불일치는 `InvalidDataException`, 미등록(0)은 종전 수락 경로 유지 — 정상 프레임·와이어 불변.
- **KI-54 해결** — 수신 측 object 디스패치에 회복 경로가 없어, 프로토콜 DLL 을 분리하고 그 멤버를 한 번도 실행하지 않은 서버에서 **첫 클라이언트 프레임이 `KeyNotFoundException`** 으로 실패하던 문제. 하위 호환 공개 API **`MessageSerializer.RegisterAssembly(Assembly)`** 추가(`RunModuleConstructor`, 멱등) + 미등록 예외 메시지에 헤더 분해·`RegisterAssembly` 안내(예외 타입 불변). README·Public-API·SKILL 의 "module load" 서술 정정.
- 회귀 테스트 8개(GenericClassIdValidationTests 4 · ReceiveSideRegistrationTests 4 — 모듈 이니셜라이저 예외 래핑 실측 포함). 이빨 확인: ClassId 검사 무력화 시 4개 중 2개 실패. 테스트 362→370.

## 2026-11-10 (5) (상용 서버 하드닝 — KI-51·52: 진단 신설 MSGPROT019·020)

- **KI-51 해결** — `private`/`protected` 중첩 메시지의 생성 `[ModuleInitializer]` 가 CS8814 로 컴파일 실패하던 형태를 새 진단 **MSGPROT019**(Error)로 거부. `CanUseModuleInitializer` 가 모듈 수준 접근성(internal 이상)을 확인하며, 제네릭 체인은 ADR-0003 대로 캐리어 경로 유지. 캐리어 게이트도 함께 갱신해 거부 선언이 CS0311 을 방출하지 않게 했다.
- **KI-52 해결** — ① 사용자 멤버 이름이 생성 멤버(`MessageId`·`Initialize`·`Serialize`·`Deserialize`·`__*`)와 충돌 → 새 진단 **MSGPROT020**(Error, 메서드는 시그니처 일치 시에만). ② `ref struct` 메시지 → 기존 `MSGPROT010` 사유 추가. ③ 키워드 멤버명(`@event`) → verbatim `@` 로 방출.
- `AnalyzerReleases.Unshipped.md` 에 MSGPROT019·020 등록. README·SKILL·Public-API 동기화(Skills-Sync 규칙 — 진단은 공개 표면). 회귀 테스트 10개(MSGPROT019 3 · MSGPROT020 7). 테스트 352→362.

## 2026-11-10 (4) (상용 서버 하드닝 — KI-49·50: 진단 없는 컴파일 실패 2건)

- **KI-49 해결** — 재그 배열(`int[][]`·`string[][]`·`Payload[][]`) 멤버의 **판독** 생성 코드가 `new int[__len][]` 대신 `new int[][__len]` 을 방출해 CS1586+CS0178 컴파일 실패(진단 없음). `GetArrayCreation` 헬퍼로 "가장 안쪽 요소 + 첫 rank 길이 + 빈 `[]`" 형태 방출. 1차원 텍스트·와이어 불변.
- **KI-50 해결** — 벌크 `List<T>` 고속 경로 판정이 `CollectionsMarshal` 타입 존재만 봐서 **.NET 8+ 전용 `SetCount`** 를 net6.0/net7.0 소비자에게 방출(CS0117). `HasAsSpan`(쓰기)/`HasSetCount`(읽기) 로 분리하고 `SetCount` 부재 시 기존 폴백 루프 사용 — 어느 조합이든 와이어 동일.
- 회귀 테스트 3개(재그 배열 실행 왕복 / SetCount 부재 프로필 / SetCount 존재 역방향 가드). 이빨 확인: 옛 방출식으로 되돌리면 실제 CS1586+CS0178 이 재현된다. 테스트 349→352.
- 문서: `Improvement-Review-Gaps` 의 "재귀 배열 = 결함 아님" 판정을 정정.

## 2026-11-10 (3) (상용 서버 하드닝 — KI-48: 선할당 가드 정확화)

- **KI-48 해결** — 가변 요소 컬렉션의 할당 전 가드가 "요소 최소 1바이트" 가정이라 `decimal`(16B)·`string`/컬렉션(4B)·고정 크기 구조체(멤버 합) 요소에서 프레임 대비 최대 16배 선할당이 가능했다(OOM DoS). `GetMinimumElementWireSize` 로 요소별 **하한**을 계산해 `(long)개수 × 최소 ≤ Remaining` 으로 강화 — 하한이므로 정상 프레임 거부 없음, 와이어·공개 API 불변.
- 회귀 테스트 4개(decimal·string·구조체 요소 거부 + 정상 왕복 역방향 가드). 이빨 확인: 최소 크기를 1로 되돌리면 3개 실패. 테스트 345→349.
- 문서: `Feature-Spec` F3 의 컬렉션 가드 규칙을 요소 최소 와이어 기준으로 갱신.

## 2026-11-10 (2) (상용 서버 하드닝 — KI-47: 구조체 재귀 깊이 가드)

- **KI-47 해결** — 컬렉션/배열을 거쳐 자기 자신으로 재귀하는 **구조체** 페이로드가 중첩 깊이 가드를 우회해 `Stack overflow.`(catch 불가, 프로세스 즉사)에 도달하던 원격 DoS 경로. KI-14 의 "값 타입 중첩은 계상하지 않는다" 근거가 직접 포함에만 참이었다.
- 수정: 그래프 수집 후 값 타입→값 타입 엣지로 자기 도달성을 계산해 `RequiresNestingDepthGuard` 를 표시하고 그 구조체에만 `EnterNestedObject`/`LeaveNestedObject` 를 방출. 참조형 경유 순환은 이미 계상되므로 제외 — **비재귀 구조체의 생성 코드·비용은 그대로**이고 Enter/Leave 는 바이트를 쓰지 않아 와이어도 불변.
- 회귀 테스트 4개(기본 상한 거부 · 상향 상한 성공+값 보존 · 쓰기 상한 거부 · 평면 구조체 가드 미방출 생성 텍스트). 이빨 확인: 가드 계산을 끄면 3개 실패. 테스트 341→345, Sandbox 종료 코드 0, Release 빌드 오류 0.
- 문서: KI-14 조치 문단의 값 타입 계상 근거를 컬렉션 재귀 예외와 함께 정정.

## 2026-11-10 (1) (상용 서버 하드닝 — 신뢰 경계 3건: KI-44·45·46)

- **KI-44 해결** — `PooledBuffer` 사본을 **서로 다른 스레드**가 동시에 Dispose 하면 같은 대여 배열이 `ArrayPool` 에 두 번 반납되던 제품 레이스(KI-37 의 남은 창). 배열 필드를 `Interlocked.Exchange(ref Buffer, null)` 로 원자 회수해 승자만 반납. 브로드캐스트(1회 직렬화 → N세션 송신 큐 → 각 IO 완료 스레드 Dispose)에서 세션 간 데이터 혼입으로 이어지는 경로였다.
- **KI-45 해결** — 컬렉션 길이 접두사 판독 5개 변형이 −2…`int.MinValue` 를 전부 null 로 복호하던 것을 문자열(KI-6)과 같은 정책으로 통일: −1 만 null, 그 밖의 음수는 `InvalidDataException`(RG-02 잔존).
- **KI-46 해결** — `MessageBufferReader.ReadBoolean` 이 0 이 아닌 모든 바이트를 true 로 받아들이던 것을 0·1 한정으로 강화(RG-07 잔존).
- 세 변경 모두 **정상 프레임 결과 불변**(writer 는 −1/≥0 길이와 0·1 bool 만 기록)이며 와이어 포맷·공개 API 시그니처·의존성·버전(3.2.1) 변경 없음.
- 회귀 테스트 9개 추가(동시 Dispose 1 · 컬렉션 음수 길이 3 · bool 5). 이빨 확인: 제품 수정을 각각 되돌리면 해당 테스트가 실패. 테스트 332→341(net8.0·net9.0 각각), Sandbox 종료 코드 0, Release 빌드 오류 0.
- 상세: [Known-Issues](../06-Troubleshooting/Known-Issues.md) KI-44·45·46

## 2026-09-30 (2) (공개 API 변경 → Skills 반영 규칙 — AGENTS.md)

- **AGENTS.md 핵심 원칙 1(문서 우선)에 "Skills 갱신" 규칙 추가** — 공개 API(공개 타입·메서드·MSGPROT 진단·예외 동작)를 추가·수정·제거했을 때는 같은 세션에서 `skills/messageprotocol/SKILL.md` 에도 반영. 트리거는 README 갱신 규칙과 동일한 공개 API 변경 기준. 결정 배경·기각된 대안(절차+훅 방식): [ADR-0009](../05-Decisions/ADR-0009-Skills-Sync-Rule.md)
- 메커니즘은 AGENTS.md 한 곳만 — doc-sync 스킬·HARNESS.md·doc-guard.ts 는 사용자 결정으로 미수정(HARNESS.md 자체 규약과의 편차 포함, ADR-0009 에 기록). reviewer 검토 생략(사용자 결정).

## 2026-09-30 (1) (에이전트용 사용자 매뉴얼 스킬 신설)

- **`skills/messageprotocol/SKILL.md` 신설** — 라이브러리 소비자(다른 프로젝트에서 MessageProtocol 을 쓰는 에이전트) 관점의 영어 사용자 매뉴얼 스킬. pi·Codex·Claude Code 호환 SKILL.md 형식(YAML frontmatter).
- 구성: Overview / Quick Start / Declaring Messages(전체 속성·지원 멤버 타입) / Runtime API / Exceptions & Errors(MSGPROT001–018 전수 + 런타임 예외 원인→해결) / Cautions(오용 패턴) / Advanced(풀링·중첩 깊이 상한·제네릭 구성 수동 제어·수동 구현·컨텍스트·저수준 와이어 타입·Unity 프로필). 공개 API 전수(Source/ public 타입 18종) 기준 작성.
- 라이브러리 코드·와이어 포맷·공개 API 무변경 — 신규 문서 아티팩트만 추가. README 미갱신(라이브러리 기능 변경 없음). CONTEXT.md 저장소 섹션에 `skills/` 한 줄 반영.

## 2026-09-22 (1) (3.2.1 — 코드 주석 영어화, 라이브러리 소비자 접근성)

- **버전 3.2.0 → 3.2.1** (패밀리 범프, 저장소 관례) — 패키지에 실리는 XML doc·주석·메타데이터 텍스트 전반의 변경이므로 패치 범프. 결정 배경·내용: [ADR-0008](../05-Decisions/ADR-0008-English-Code-Comments.md)

- **규약 확정**: 모든 코드 주석(`//`·`///` XML doc), 테스트 진단 문자열, 한국어 테스트 메서드명을 영어로 통일. 결정 배경·범위·예외: [ADR-0008](../05-Decisions/ADR-0008-English-Code-Comments.md), [CONVENTIONS](../00-AI/CONVENTIONS.md) "코드 주석" 섹션 신설. 라이브러리 소비자가 IntelliSense·예제·테스트 리포트에서 읽는 텍스트의 국제 접근성 확보가 목적.
- **변경 범위**: `Source/`·`Test/`·`Sandbox/` 57개 파일 — 한국어 주석 약 1,550줄 전량 영어화(단순 직역이 아니라 WHY/소비자 관점 재작성), 한국어 테스트 메서드명 259개 영어 snake_case 개명, 진단 문자열(Check·Assert 메시지·failures.Enqueue) 약 60곳 영어화. `Legacy/`(읽기 전용 아카이브)·`obj/`·`bin/`·`Document/` 볼트(한국어 유지)는 제외.
- **예외 유지**: UTF-8/비ASCII 직렬화 검증용 페이로드 리터럴(`"한글·日本語·🌟"`, `'한'`, `"경계값"` 등 16줄)은 테스트 데이터이므로 한국어 유지하고 각 위치에 의도를 밝히는 영어 주석 부착.
- **코드 무변경**: 와이어 포맷·공개 API 시그니처·코드 로직·테스트 로직 불변(diff는 주석·문자열 리터럴·식별자명만). README 미갱신 — 공개 API·기능 변경이 없기 때문.
- **검증**: `dotnet build` 오류 0(경고 4종은 사전 존재 확인), 단위 테스트 332×2 TFM(net8.0/net9.0) 전부 통과, Sandbox 전 시나리오 통과, 한국어 주석·한국어 식별자 grep 0줄, 잔여 한국어는 페이로드 화이트리스트 16줄뿐.

## 2026-09-14 (5) (3.2.0 — 생성기 Roslyn 4.3 기본화, Unity nuget.org 직접 소비)

- **정책 전환**: `RoslynAnalyzerApiVersion` 기본값 4.14.0 → **4.3.0** — 생성기 패키지가 기본 빌드·CI·nuget.org 게시물부터 Unity 6.0 LTS(에디터 번들 Roslyn 4.3) 에서 CS9057 스킵 없이 로드된다. 구 Roslyn 참조는 상위 컴파일러(최신 SDK 4.14 포함)에서 하위호환 동작하므로 Unity·.NET 이 단일 패키지로 통일 — DS_RPC 식 `-unity` 접미사 이중 트랙 폐기(기존 3.1.0-unity 는 로컬 피드 낙구 폴백용).
- RS1024 오탐(4.3 번들 구버전 분석기가 SymbolEqualityComparer 위임 커스텀 comparer 를 못 알아봄)은 프로젝트 전역 NoWarn 대신 발생 파일에 국소 `#pragma warning disable RS1024` 로 억제 — 향후 다른 코드의 진짜 위반은 계속 경고로 잡힌다.
- 버전 3.1.0 → 3.2.0 (패밀리 범프, 저장소 관례). 생성기 기능 코드는 무변경(RS1024 pragma·주석만 추가) — 와이어·공개 API·런타임 무변경.
- 검증: 단위 테스트 332×2 TFM 통과(4.3 컴파일 생성기), Sandbox 45 시나리오 통과, 3.2.0 nupkg 내부 DLL netstandard2.0·AssemblyRef Microsoft.CodeAnalysis(CSharp) 4.3.0.0(System.Reflection.Metadata), 기본 경로 경고 0(국소 pragma 억제).
- `README` 갱신 — Version 2.3.9 낙구 정정, MessageProtocol 패키지 서술을 의존성 전파 방식으로 정정(동봉 방식은 2.x 유물), Unity 설치 안내에 3.2.0 Roslyn 4.3 호환 명시. `Packages`·`CONTEXT` 버전 동기화.

## 2026-09-14 (4) (Unity 6.0 LTS 생성기 재빌드 경로 확립)

- `Source/Directory.Build.props` 에 `RoslynAnalyzerApiVersion`(기본 4.14.0) 신설, `MessageProtocol.CodeGenerator.csproj` 의 Microsoft.CodeAnalysis.CSharp 참조을 프로퍼티로 전환 — 기본 빌드/CI/nuget.org 게시 동작 불변. Unity 6.0 LTS(에디터 Roslyn 4.3)용은 `-p:RoslynAnalyzerApiVersion=4.3.0 -p:Version=3.1.0-unity` 오버라이드로 재빌드(DS_RPC 와 동일 패턴). CS9057 로 인해 4.14 참조 DLL 이 Unity 에서 조용히 스킵되는 문제 해결.
- 로컬 피드 `unity-nuget/MessageProtocol.CodeGenerator.3.1.0-unity.nupkg` 를 현재 소스(3.1.0, KI-43 수정 포함) 기준 4.3.0 재빌드로 교체. 검증: DLL netstandard2.0·AssemblyRef Microsoft.CodeAnalysis(CSharp) 4.3.0.0(System.Reflection.Metadata). 기본 4.14 경로 단위 테스트 332×2 TFM 통과. [Packages](../03-Reference/Packages.md) 버전·빌드 구성에 절차 기록.

## 2026-09-14 (3) (하네스 전환 — UniNet PI 하네스 도입)

- 기존 하네스 제거 — `.cursor/`(에이전트·훅·ds-document-vault 스킬), `.pi-glla/`, `.pi-subagents/` 삭제, 구 워크플로 기반 `AGENTS.md` 전면 교체. 결정 배경·내용: [ADR-0007](../05-Decisions/ADR-0007-harness-switch-to-pi.md)
- UniNet과 동일한 PI 하네스 구축 — `.pi/`(reviewer 에이전트, doc-guard 훅, doc-sync·review-until-clean·review-structure·review-security·review-performance 스킬)
- 하네스 구성표 [HARNESS](../00-AI/HARNESS.md) 신설, doc-sync 스킬·AGENTS.md는 기존 Vault 구조(00-AI·_meta·05-Decisions)를 읽고 쓰도록 적응. `Known-Issues` 의 구 감사 원장(`.pi-glla`) 참조 문구 정리. 코드·테스트·기존 문서 구조 불변

## 2026-09-14 (2) (3.1.0 상용화 독립 재검증)

- `Commercial-Readiness-Review` 에 3.1.0 재검증 섹션 추가 — HEAD 에서 빌드/테스트/Sandbox 실측 재현(332×2 TFM·Sandbox exit 0·Source 경고 0), 코어 런타임 5파일 직접 감사, 생성 코드 실방출물 검사. 결론(채용 가능)·제약 목록 변동 없음.

## 2026-09-14 (패키지 3.1.0 릴리스)

- `Source/Directory.Build.props` 버전 3.0.0 → 3.1.0. 배포는 태그 `v3.1.0` 로 GitHub Actions(nuget-publish)가 게시 — 파이프라인이 태그에서 버전을 추출해 pack·nuget push. 내용: KI-43 충돌 판정 게이트 완결(3차 수정·회귀 테스트 9개). 와이어·공개 API·의존성 무변경.
- `Packages`·`CONTEXT` 버전 서술 동기화.

## 2026-09-13 (4) (KI-43 3차 — 2차 일원화 회귀: 크로스 어셈블리 순수 캐리러 오탐)

- **KI-43 3차 수정** (`GenericConstruction.cs`): 리뷰 라운드 2가 2-컴파일레이션 재생으로 확정한 2차 회귀 — 캐리러 방출 조건 일원화가 메타데이터 전용 선언(참조 어셈블리 PE, `DeclaringSyntaxReferences` 없음 → 게이트의 partial 판정 거짓 negative)을 "생성 거부될 선언"으로 오판해, 프로토콜 DLL(선언+생성) + 게임 DLL(순수 캐리러) 표준 구성(KI-42)이 거짓 MSGPROT008 으로 깨졌다. `ValidateConstructionEntries` 의 캐리러 가드를 이 컴파일 소스 선언 한정으로 적용 — 외부 선언은 원 컴파일 게이트가 검증, 크로스 어셈블리 중복은 ADR-0005 런타임 감지 계약 유지(게이트 자체 미수정). 015 피어 체크는 가드 결과를 재사용해 게이트 중복 호출 제거. 회귀 테스트 1개 추가(`RunGeneratorWithMetadataBase` 2-컴파일레이션: 베이스 PE 방출 + 소비자 순수 캐리러 → 진단 0·캐리러 방출·컴파일 오류 0. 이빨 확인: 가드를 2차 형태로 되돌리면 실패), 331→332×2 TFM.
- `Known-Issues` KI-43 3차 기록, `Feature-Spec` MSGPROT008 사유 서술에 소스 선언 한정 계약 반영, `Commercial-Readiness-Review` 실측 기준선 갱신(332×2 TFM·Source 경고 0 정정 서술).

## 2026-09-13 (3) (KI-43 2차 — 리뷰 라운드 발견 잔존 트리거)

- **KI-43 2차 수정** (`GenericConstruction.cs`·`MessageCodeGenerator.cs`·`TypeMetadata.cs`): 리뷰 라운드에서 같은 결함류 잔존 3건 확인·수정. ① 게이트가 MSGPROT002(중첩 컨테이닝 non-partial)로 거부될 타입을 카운트 → 같은 ID 의 정상 타입 거짓 양성 014/015(`IsNestedContainingTypesPartial` internal 승격으로 Generate 와 판정 공유). ② 구성 캐리러 가드가 018 만 보아 001·002·005·010·013 으로 거부될 선언의 캐리러가 방출 → CS0311 — 방출 조건을 제네릭 게이트 판정으로 일원화(3곳 조각 복제 제거). ③ MSGPROT017(해시 0 Child) 게이트 제외(규약 완결 — `TypeMetadata.IsHashZeroGroupElement` 단일화). 회귀 테스트 5개 추가(이빨 확인: 2차 수정 되돌리면 4개 실패 × 양 TFM), 326→331×2 TFM.
- `Commercial-Readiness-Review`: 1차 “유일한 실결함” 서술 정정, 테스트 331 반영, 운영 주의에 **어셈블리 간 와이어 ID 유일성**(014/015 게이트는 컴파일 단위 한정 — 프로토콜 DLL+게임 DLL 분리 시 조립 ID 충돌은 로드 시에만 발견, 해시 ID 1,000개 기준 생일 충돌 ~3%) 추가.
- `Known-Issues` KI-43 항에 2차 수정 기록, `Feature-Spec` MSGPROT008 사유 목록 갱신(선언부 생성 거부 사유 전부 + 캐리러 방출 조건 일원화).

## 2026-09-13 (2) (3.0.0 상용화 재검증 패스 — KI-43)

- **KI-43 해결** (`Source/MessageProtocol.CodeGenerator/GenericConstruction.cs`·`MessageCodeGenerator.cs`): KI-31 “실제로 등록될 형태만 센다” 충돌 판정 게이트가 3.0.0 신규 거부 경로를 반영하지 않았다. 정의 밖 kind 값(MSGPROT018, decode 실패→Automatic 폴백)과 계층 위반(MSGPROT003/004) 선언이 카운트되어, 같은 조립 ID/런타임 키의 정상 타입이 거짓 양성 MSGPROT014/015 로 생성·캐리러를 잃었다. 게이트에 018 정합성 검사(비제네릭·제네릭 양쪽) + 계층 판정(심볼 전용 `ValidateRootHierarchy` 를 internal 승격해 Generate 와 판정 공유) 추가. 제네릭 변형 부수 결함: 018 불일치 선언의 구성 캐리러가 방출되어 CS0311 컴파일 불가 생성 코드 — `ValidateConstructionEntries` 가 해당 구성을 MSGPROT008 로 거부. 회귀 테스트 3개(이빨 확인: 수정 전 전부 실패), 테스트 323→326×2 TFM.
- `Commercial-Readiness-Review` 를 3.0.0 기준으로 재검증 갱신: Release 빌드 경고 0·테스트 326×2 TFM·Sandbox 45/45, 3.0.0 델타 감사표(FNV-1a 결정성·kind 추론·와이어 ID 유일성·패키징 의존성 전파 독립 재실증·신뢰 경계 가드 유지·스레드 안전·GC), 운영 주의(동일 버전 재팩 시 전역 캐시 오염) 추가.
- `Known-Issues` KI-43 등록, `Feature-Spec` MSGPROT008 사유 목록에 “선언부 018 불일치 구성” 추가.

## 2026-09-13 (MessageProtocol 단일 설치로 CodeGenerator 전파)

- `Source/MessageProtocol/MessageProtocol.csproj`: CodeGenerator `ProjectReference`에서 `ReferenceOutputAssembly="false"` 제거 — NuGet pack 이 nuspec 의존성 `MessageProtocol.CodeGenerator` 를 생성, 이제 `MessageProtocol` 단일 설치로 Core·CodeGenerator 가 함께 설치된다. 기존 `analyzers/dotnet/cs` DLL 동봉 타깃(`IncludeCodeGeneratorAnalyzerInPackage`) 제거(동봉 → 의존성 전파로 전환, 이중 적용 방지).
- 실증: 로컬 피드 3패키지 → 소비자 프로젝트에서 `MessageProtocol` 만 참조해 복원 그래프에 Core·CodeGenerator 포함 + 생성기 전용 멤버(`MessageId`) 컴파일 성공. 주의점 2건 기록: ① `ReferenceOutputAssembly=false` 면 의존성 미생성, ② PackTask 가 의존성에 강제하는 `exclude="Build,Analyzers"` 는 전이 소스 생성기 적용을 막지 않음. 검증 시 글로벌 NuGet 캐시의 구버전 nupkg 가 로컬 피드를 가려 결과를 오염시킬 수 있음 — `RestorePackagesPath` 로 격리(`Packages.md` 패키지 관계 참고).
- 솔루션 빌드 오류 0, 테스트 323×2 TFM 통과, Sandbox 45 시나리오 통과.
- 3패키지 NuGet `<Description>` 을 영어 기능 중심 설명으로 전면 보강(검색 노출용 `<PackageTags>` 추가) — 컴파일 타임 직렬화·자가 등록·pooled 경로·Unity 호환 등 README 근거 내용만 기술.

## 2026-09-11 (4) (3.0.0 배포)

- 버전 2.4.0 → **3.0.0** (`Source/Directory.Build.props`) — 파괴 변경 릴리스: `MessageCategoryAttribute`·4종 종류 속성 제거, `[Message(MessageKind, id, category)]` 단일화, `MessageFlag` 멤버 개명(Parent/Child/IdMessage). 와이어 형식 불변.
- 분석기 릴리스 컷: `AnalyzerReleases.Unshipped.md`(010–018 신규 + 007 제거) → `Shipped.md` `## Release 3.0.0` 으로 이관, Unshipped 는 스켈리턴으로 리셋.
- `CONTEXT` 패키지 요약·`Packages` 버전 표기·`Feature-Spec` MSGPROT007 히스토리 주석을 3.0.0 으로 동기화.
- 태그 `v3.0.0` 푸시로 nuget-publish 파이프라인(빌드→테스트 양 TFM→Sandbox→3패키지 pack→발행)이 3.0.0 을 nuget.org 에 발행한다. 발행 후 실재 확인 절차는 `Packages.md` 참조.

## 2026-09-11 (3) (MessageKind 멤버 개명 ParentMessage→Parent · ChildMessage→Child)

- `MessageKind.ParentMessage`→`Parent`, `MessageKind.ChildMessage`→`Child` 개명(와이어 비트·진단 ID 불변) — `MessageFlag.Parent`/`Child` 와 이름을 맞춘다. 사용처 전부 동기화: 생성기 비교식·진단 문구(MSGPROT016/017), Test·Sandbox 속성 문법 47곳, README·GLOSSARY·Feature-Spec·Public-API 표기. 코드 개명은 순수 리네임이라 왕복·와이어 단언은 전부 무수정 통과(의미 불변).

## 2026-09-11 (2) ([Message] 단일 선언 속성 · MessageKind 통합)

- 메시지 종류 선언을 `[Message(MessageKind kind = Automatic, uint id = 0, MessageCategory category = Category0)]` 단일 속성으로 통합 — `StandaloneMessageAttribute`·`GroupRootMessageAttribute`·`GroupElementMessageAttribute`·`NonIdMessageAttribute` 제거(공개 API 파괴 변경).
- 신규 공개 열거 `MessageKind`(Automatic/Standalone/ParentMessage/ChildMessage/NonId, `Source/Shared/MessageKind.cs` 단일 소스 — Core·CodeGenerator 링크). Automatic 은 기존 [Message] 추론(조상 메시지 → Child, 동일 컴파일 파생 → Parent, 나머지 → Standalone). id 생략(0) = FullName 해시(모든 Id 종류 공통), 명시 = 수동(Automatic+수동 조합 가능, 수동 0 은 표현 불가).
- 공개 `MessageFlag` 멤버 개명: GroupRoot→Parent, GroupElement→Child, StandaloneOrGroup→IdMessage — 와이어 비트 값 불변(테스트가 헤더 바이트로 고정).
- 신규 진단 `MSGPROT018`([Message] 인자·종류 불일치): NonId 에 id·category 인자, 정의 밖 MessageKind 값. `AnalyzerReleases.Unshipped.md` 등록(KI-12: 마크다운 자동 서식이 구분 행을 바꿔치기해 sed 로 복구 — 재발 확인). `MSGPROT007`(속성 중복) 은 단일 속성화로 발생 불가 — 디스크립터·검사 코드 제거, Shipped 히스토리 보존, Feature-Spec 히스토리 주석 처리.
- 생성기: `TypeMetadata.TryDecodeMessageAttribute`(MessageKind/MessageCategory/정수 인자 해독), `TypeMetadataValidator.TryValidateMessageAttributeConsistency`, `ValidateRootHierarchy` 메타데이터 체인 기반으로 교정(추론 Parent 도 조상-Parent 검사에 포착), 제네릭 구성 검증이 NonId 선언 거부.
- 테스트 319→323: MSGPROT018 3종(NonId+id, NonId+category, 정의 밖 kind 값 5·99), kind×id 매트릭스(kind Standalone 해시==Automatic 해시 동일 FullName 비교, Automatic+수동 id 300 → 0x2000012C, ChildMessage id 0 → 해시 해석·헤더 0x80), 기존 왕복·와이어 단언은 속성 문법만 이전해 무수정 통과(의미 불변). Sandbox 전 시나리오 통과. 전 솔루션 빌드 오류 0.
- `README.md` 전면(속성 표→MessageKind 표, 예제·[Message] 서브섹션 재제목, 진단 표 MSGPROT016/017/018 갱신), `Feature-Spec` F2·F5, `Public-API`, `GLOSSARY` 동기화. 버전 2.4.0 유지.
- 범위 밖: DS_RPC 마이그레이션(사용자 지시 — 별도 작업, 이 시점부터 DS_RPC 컴파일 깨짐), Legacy/.

## 2026-09-11 (MessageCategoryAttribute 제거 · 속성 생성자 통합)

- `MessageCategoryAttribute` 제거(공개 API 파괴 변경) — category 니블은 이제 각 메시지 속성 생성자의 `MessageCategory` 인자로 지정한다. `[Message(MessageCategory)]` 오버로드 신규.
- `StandaloneMessage`/`GroupRootMessage`/`GroupElementMessage` 에 4개 생성자 오버로드: 무인수(= FullName 해시 ID, `Category0`), `(MessageCategory)`(해시 ID + category), `(uint id)`(수동, 기존 호환), `(uint id, MessageCategory)`. 해시 ID 는 `[Message]` 와 동일한 `MessageIdHash.FromFullName`(FNV-1a 32→24비트). Id 프로퍼티는 수동 할당 시에만 값(`uint?`, null 이면 해시).
- 진단 확장 — 해시 ID 충돌(`MSGPROT016`)·요소 해시 0(`MSGPROT017`)·카테고리 범위(`MSGPROT013`)가 무인수 explicit 속성에도 동일 적용. 와이어 형식 불변(헤더 니블 배치 동일).
- `NonIdMessage`·`GenericMessageAttribute` 는 변경 없음 — NonId 헤더(1바이트)도 category 니블을 실리지만 실사용 사례가 없어 속성 추가는 보류(필요 시 생성자 오버로드로 확장).
- 생성기 `TypeMetadata`(`DecodeAttributeArguments` — 정수 인자=수동 Id, enum 인자=category)·`TypeMetadataValidator`(범위 검사 신규 위치 이전)·`AttributeReferences`·`MetadataNames` 정리.
- 테스트 316→319: 무인수 `[StandaloneMessage]` 가 `[Message]` 와 동일 해시 MessageId 를 생성(동일 FullName 두 컴파일 비교), 수동 id+category 오버로드 와이어 반영(`0x23000005`·헤더 `0x23`), category 전용 생성자 루트 헤더(`0x42`)·해시 0 아님. 기존 진단 테스트 전부 신규 문법으로 이전(왕복·와이어 단언은 무수정 통과 — 의미 불변 확인). Sandbox 통과.
- `Feature-Spec` F2·F5, `Public-API`, `GLOSSARY`, 루트 `README.md` 동기화. 버전 2.4.0 유지(사용자 지시).

## 2026-09-10 ([Message] 자동 선언 · 크로스 어셈블리 파생)

- `[Message]` 무인수 자동 선언 속성 신규 (`MessageProtocol.Core`) — 종류(Standalone/GroupRoot/GroupElement)는 상속 계층에서 자동 추론(조상 메시지 → 요소, 동일 컴파일 `[Message]` 파생 → 루트, 나머지 → 독립), ID 는 타입 FullName 의 FNV-1a 32비트 → 24비트 마스크 해시. 알고리즘·FullName 형식(BCL `Type.FullName` 관례)은 런타임·생성기 공유 단일 소스 `Source/Shared/MessageIdHash.cs` 로 동결.
- 제네릭 선언부에 `[Message]` 적용 시 선언 MessageId 만 해시 대체 — 닫힌 구성 등록은 기존 `[GenericMessage(typeof(…), ClassId)]` 수동 방식 유지(`GenericConstruction` 수용 확장).
- 크로스 어셈블리 파생 지원 — 다른 프로젝트(참조 어셈블리)의 메시지 베이스를 상속한 클래스에 속성을 붙이면 참조 베이스 계층까지 심볼 추적해 생성·등록. `[Message]` 조상은 그룹 요소의 루트 요건을 만족(참조 베이스는 선언부 어셈블리에서 확정된 플래그 유지 — 소비 컴파일에서 재해석 없음).
- 신규 진단: `MSGPROT016`(FullName 해시 MessageId 충돌 — 이름 변경·명시적 속성 전환 안내, 자동 재해시 없음), `MSGPROT017`(그룹 요소 위치 해시 0 거부). `AnalyzerReleases.Unshipped.md` 등록.
- 생성 partial 선언부가 원본 접근성(`internal` 등)을 따르도록 수정(`TypeMetadata.AccessibilityKeyword`) — public 아닌 메시지 타입 지원.
- 테스트 309→316: `[Message]` 추론 왕복(독립/그룹 object dispatch), 해시 ID 알고리즘 핀(리터럴 단언), 제네릭 선언부 해시 구성 왕복, 크로스 어셈블리 상속 요소 왕복(NetStandardFixtures 베이스), `MSGPROT016`/`MSGPROT017` 진단. 전 솔루션 빌드 0 오류, Sandbox 통과.
- `Feature-Spec` F2·F5, `Public-API`, `GLOSSARY` 동기화. 버전 2.3.9 → 2.4.0.
- 루트 `README.md` 에 `[Message]` 사용법 추가 — QuickStart 팁(무설정 선언 안내), 속성 표 행, 전용 서브섹션(종류 추론 규칙·FullName 해시·동결 고지·충돌 정책·크로스 어셈블리 파생·제네릭 선언부·internal 지원·`MessageIdHash` 헬퍼), 진단 표 `MSGPROT016`/`MSGPROT017` 행.
- Sandbox S15 신규 — `[Message]` 자동 선언 실행 검증: Standalone 추론 round-trip·MessageId=FullName 해시 조립 단언, GroupRoot/GroupElement 추론 object dispatch, 요소 헤더 플래그(GroupElement 니블)·해시 ID 3바이트 빅엔디언 와이어 검증. 4체크 통과.

## 2026-09-09 (README 전면 재작성)

- 루트 `README.md` 벤치마크 섹션에 경쟁제 비교 상세 확장 — `Performance-Comparison` 전체 이관: 4종 형태 × 직렬화/역직렬화 속도 8행(플랫·문자열 헤비·그래프·대형, MemoryPack 1.21.4 / MessagePack-CSharp 3.1.4, 동일 머신·동일 BDN Job), GC 카운터 할당 4행, 와이어 크기 4행, 그래프 형태 상이·프레이밍 포함 여부·변동성 공정성 주의, 라이브러리별 특성 노트. 결론 문구(전 영역 최속~동급, 참조 추적 수행하며 트리 변형보다 빠름) 포함.
- 루트 `README.md` 를 영어 사용자용 문서로 전면 재작성 — 기존 한국어 개요(54줄)를 교체. 필수 섹션: QuickStart(설치 + `[StandaloneMessage]` 최소 예제, `SerializePooled` 풀링 경로)·F1–F10 전 기능 사용 가이드(와이어 헤더, 메시지 종류/카테고리, 멤버 타입, 멤버 제어, 컴파일 타임 코드 생성, 런타임 `MessageSerializer`, 성능 계약, 호환성, 패키지 구성, 검증 산출물)·주의 사항(`PooledBuffer` 정확 1회 반납, 불신 입력 진입 거부, 중첩 깊이 상한 64, Unity 폴백 프로필)·벤치마크 실측(`Performance-Baseline` 큐레이션 표 + bench-compare 경쟁제 비교, 측정 환경 명기, raw 아티팩트 덮어쓰기 주의 공개). 작성 서브에이전트 + 신규 관점 리뷰어 서브에이전트 2라운드 반복(round 1 ISSUES: serializer 스니펫 using 누락·벤치마크 출처 불명확 → 수정 → round 2 CLEAN), 리뷰 아티팩트 `artifacts/readme-review-round-1.md`·`-round-2.md`·`readme-review.md`.

## 2026-09-09 (성능 비교 실측)

- [Performance-Comparison](../04-Improvements/Performance-Comparison.md) 신규 — DS_MessageProtocol vs MemoryPack 1.21.4 · MessagePack-CSharp 3.1.4 동일 머신·동일 BDN Job 실측(4종 메시지 형태 × 직렬화/역직렬화 24항목). 결론: 전 영역 DS 최속~동급(경쟁이 더 빠른 항목 없음), 기본 할당·와이어 동급, 공유 그래프 참조 추적·`SerializePooled`·헤더 내장은 DS 유일 이점. 그래프 비교 시 경쟁 2종의 참조 추적 미지원으로 트리 변형 측정임을 명시. 측정 프로젝트는 gitignored 일회성(`artifacts/bench-compare/`), 저장소 추적 파일 무변경·테스트 309/309 × 2 TFM 유지 확인.

## 2026-09-09 (기능 비교 — 미지원 기능 후보 등록)

- `Feature-Spec` 범위 밖에 "추후 재검토 후 구현 예정" 절 신설 — MessagePack·MemoryPack 기능 비교(2026-09-09)에서 미지원으로 확인된 4가지(`Dictionary`·nullable 멤버 타입, varint, 스트리밍 I/O, 기존 인스턴스 역직렬화)를 구현 후보로 등록하고 구현 시 고려 사항(와이어 호환 여부 등)을 명시. 스키마 진화(ADR-0006 확정)·압축·Typeless 등 나머지는 여전히 범위 밖 유지.

## 2026-09-09 (상용화 개선 패스)

- KI-42 해결 — 교차 어셈블리 파생의 `new` 수식어 오남용: 메타데이터(참조 DLL) abstract 베이스에서도 무조건 `new` 를 붙여 CS0109 4건/타입, 구체 메타데이터 베이스에서도 internal `Initialize()` 로 1건/타입 — `TreatWarningsAsErrors` 소비자(프로토콜 DLL + 서버/클라이언트 DLL 분리 표준 구성) 빌드 실패. `BaseEmitsStaticContract` 가 abstract 를 메타데이터만으로 먼저 걸러내고 `Initialize` 의 `new` 는 소스 베이스에서만(`isModuleInitializer` 플래그). 회귀 테스트 4개(베이스를 별도 어셈블리로 컴파일하는 `RunGeneratorWithMetadataBase` 헬퍼 — 실패 사전 확인, IVT 개방/비개방 쌍 포함). Serialize 오버로드는 첫 인자 타입이 타입마다 달라 가릴 수 없음을 확정.
- `DeserializeExact` 추가 — 전체 소비 검사 역직렬화 옵션 API(제네릭·object dispatch): 남은 바이트가 있으면 `InvalidDataException` — [Commercial-Readiness-Review](../04-Improvements/Commercial-Readiness-Review.md) 권고 조치 2 이행. 스키마 표류(ADR-0006 레이아웃 동결 위반·필드 제거)를 조용한 데이터 유실 대신 fail-fast 로 전환, 와이어 무영향. 회귀 테스트 5개(깨끗한 프레임 왕복·남은 바이트 거부·기본 `Deserialize` 의 접미 허용 대조군·제네릭 구성 프레임).
- 리뷰 라운드 보강 — KI-42 IVT 고리: 베이스 어셈블리가 `[InternalsVisibleTo]` 로 소비자에게 internal 을 열면 Initialize `new` 를 빼도 CS0108 이 생성 코드에 떠 빌드가 깨진다(이번 패스가 도입한 퇴행 고리). `GivesAccessTo` 로 접근 판별해 개방 베이스는 `new` 유지로 교정(회귀 2). `DeserializeExact` 커버리지 맹점 폐쇄: netstandard2.1(Unity) 폴백 프로필 실행 검증 2·빈 span `ArgumentException` 계약 1·NonId 1바이트 헤더 프레임 계약 1. `Public-API` frontmatter 날짜 정정. 테스트 296→309(net8.0·net9.0), 클린 리빌드 경고 0(기존 테스트 분석기 경고만), Sandbox 42 통과. `Public-API`·`Commercial-Readiness-Review` 갱신.

## 2026-09-09 (ADR — 스키마 진화 미지원)

- **ADR-0006: 와이어 스키마 진화 미지원 확정** — 버전 내성 스키마 제안([Proposal-VersionTolerantSchema](../02-Architecture/Proposal-VersionTolerantSchema.md))을 기각. Unity·서버가 같은 라이브러리(메시지 계약)를 함께 소비하므로 버전 혼합 피어가 없어 진화가 불필요. 위치 기반 와이어 유지, 메시지 레이아웃 동결·스키마 변경은 신규 MessageId 타입 추가로 하는 운영 규칙을 공식 컨벤션으로 확정. 제안 노트 기각 상태 전환, PENDING major 결정 항목 종결, [Commercial-Readiness-Review](../04-Improvements/Commercial-Readiness-Review.md) §1 에 ADR 링크 추가. 재검토 조건: 외부 배포(제3자 클라이언트) 전환 시 새 ADR.

## 2026-09-08 (상용화 검토)

- 상용화 적합성 검토 실시 ([Commercial-Readiness-Review](../04-Improvements/Commercial-Readiness-Review.md)) — 빌드·테스트 296×2·Sandbox 42·벤치마크 실측 및 와이어 호환성 실증 프로브. 결론: 채용 가능, 단 스키마 진화 미지원(멤버 제거·순서 변경 시 조용한 손상 실증)에 따른 운영 규칙(레이아웃 동결·신규 MessageId 확장) 정착 필요. Unity 에디터 소스 생성기 Roslyn 호환 검증 항목 추가.

## 2026-09-08 (2.3.9 릴리스)

- **2.3.9 릴리스** (태그 `v2.3.9`) — 패치: 적대적/QA 계약 스위트(패키지 바이트는 2.3.8 과 동일 — 제품 코드 무변경). 목적: ① 계약 스위트의 소비자 가시화 ② **새 테스트들의 CI(Ubuntu) 환경 검증** — 동시 스트레스트가 다른 하드웨어·OS에서, 퍼저가 CI 러너에서 굴러보는 것은 로컬 검증을 대체하는 독립 증거다. 포함 6커밋: 폴백 프로파일 퍼징(`de14402`)·캠페인 노브+15배 캠페인(`827955b`·`525e9cb`)·중단 경로 풀 무결성(`2189e77`)·이형 소비자 형태 행렬(`2d39342`). 테스트 286→296, Sandbox 42 통과, DS_RPC 로컬 팩 빌드+테스트 통과 후 태그 푸시. — **CI(Ubuntu) 검증 완료**: 게이트 통과(동시 스트레스·퍼저·이형 행렬 포함 296×2 TFM) 후 3패키지 푸시 확인 — 새 스위트의 독립 환경 증거 확보.

## 2026-09-09 (사이클 32) — 게시 아티팩트 검증 완료

- **nuget.org 게시 2.3.9 소비 검증 완료** — 색인 전파 확인(flatcontainer 목록·직접 nupkg GET 200, 50KB) 후 DRPC 전체 솔루션을 순수 nuget.org 소스로 2.3.9 복원(전역 캐시 제거·`--no-cache --force` — 캐시 히트가 아닌 진짜 다운로드 강제): 복원·빌드 0 오류, 테스트 58/58 통과. 게시 아티팩트의 소비자 이행 검증 완료 — 로컬 팩 회귀·CI 게이트에 이어 마지막 검증 고리. 함께: 발행 후 실재 확인 절차(flatcontainer 목록 + 직접 GET 200 으로 릴리스 종결)를 Packages.md 릴리스 절차에 정식화(`b414f73`), PENDING 해당 항목 종결.

## 2026-09-08 (사이클 31) — 게시 아티팩트 검증 시도

- **nuget.org 게시 2.3.9 소비 검증 시도 — 인덱스 전파 대기로 이행(PENDING 등록)**: DS_RPC 를 순수 nuget.org 소스로 2.3.9 복원 시도(전역 캐시 제거·`--no-cache --force`). 결과: 인덱스가 아직 2.3.8 까지만 나열(NU1102, "가장 가까운 버전: 2.3.8") — 업로드 수락(Actions "Your package was pushed" x3)과 색인 전파의 시차. 검증 명령을 PENDING 에 기록해 전파 후 재실행. 이 시도가 밝힌 것: 그간의 "DS_RPC 회귀"는 전부 로컬 팩 기반이었고 게시 아티팩트 직접 소비는 이번이 첫 시도였다 — 캐시 히트를 진짜 다운로드로 오인할 뻔한 함정도 캐시 제거로 방어됐다.

## 2026-09-08 (사이클 30) — 생성기: 이형 소비자 형태 행렬

- **엑조틱 멤버/타입 모양 행렬 7건** — 합법적이지만 희귀한 소비자 형태가 깨끗한 진단(AD0001 아님)·정상 생성 중 하나로만 끝나는지 고정: 랭크-2 배열·`Span<int>`(ref struct)·튜플·`IntPtr`·`Task<int>` 멤버 → MSGPROT006, 가변 struct 메시지 → 정상 생성(값타입 루트 경로), `static`/`const` 멤버 → 와이어 제외(멤버 접근 한정 검증). 과정에서 계약 정정 2건: **readonly struct 는 메시지가 될 수 없다**(무매개변수 생성·할당 가능 멤버 요건이 모순 — init 세터는 MSGPROT011), 진단 발생 시 스텁 방출 여부는 구현 세부(계약 아님). 테스트 289→296, Sandbox 42 통과.

## 2026-09-08 (사이클 29) — 쓰기 측: 중단 경로 풀 무결성

- **직렬화 중단(게터 예외) 후 풀 무결성 통합 검증 3건** — 대여 버퍼가 부분 기록 상태로 풀에 돌아가는 예외 경로(finally-dispose)에서 이중 반납·누수·오염이 있으면 후속 직렬화가 조용히 망가진다. 중단(원인 예외 무포장 전파 확인) 직후 연속 왕복 20×10(byte[] 경로)·10(PooledBuffer 경로)·캐시 스며듬 없음을 고정 — 풀 순환 아래 실동작 검증(단위 가드의 합이 아님). 결과: **오염 0**(측정 기록). 테스트 286→289, Sandbox 42 통과.

## 2026-09-08 (사이클 28) — 퍼저: 심층 캠페인

- **퍼저 캠페인 노브 + 15배 심층 캠페인** — `MSGPROT_FUZZ_SCALE` 환경변수(기본 1, CI 속도 유지)로 온디맨드 심층 탐사 추가. 15배 캠페인 실행: 7시드×3만 변이×2진입 ≈ **42만 판독, 양 TFM 위반 0** — 상시 회귀(2천/시드)가 잡지 못하는 결함 꼬리의 깊은 구간까지 정화 확인(측정 기록). 테스트 286, Sandbox 42 통과.

## 2026-09-08 (사이클 27) — 퍼저: 폴백 프로파일

- **퍼저 코퍼스에 netstandard2.1(Unity) 폴백 생성 코드 추가** — Tests(net8/9) 코퍼스는 CollectionsMarshal 경로만 변이시켰고, 인덱서 루프 폴백 판독기는 변이 하에서 굴러본 적이 없었다. `FallbackCollections`(폴백 List·IList·배열 5형태 + NaN/-0.0/∞ 페이로드)를 7번째 시드로 추가 — 7×2,000×2 변이에서 **위반 0**(폴백 경계 유지 확인, 측정 기록). 테스트 286, Sandbox 42 통과.

## 2026-09-08 (2.3.8 릴리스)

- **2.3.8 릴리스** (태그 `v2.3.8`) — 패치: 릴리스 파이프라인 게이트 + 테스트 인프라. 패키지 바이트는 2.3.7 과 동일(제품 코드 무변경)하나, **새 CI 게이트(빌드→테스트 양 TFM→Sandbox 인수→pack→push)를 실동작 검증**하는 것이 이 릴리스의 목적이다 — 파이프라인 결함은 코드 릴리스 시점이 아니라 지금 발견되어야 한다. 포함: 퍼저 심화(`ca498e0`)·경계값 왕복 계약(`cd88644`)·동시 항패스 스트레스(`db155cc`)·버전 내성 스키마 제안 노트(`1d71a43`)·CI 게이트(`1f3e58a`). 테스트 286(246→286), Sandbox 42 통과, DS_RPC 로컬 팩 빌드+테스트 통과 후 태그 푸시.

## 2026-09-08 (사이클 26) — 릴리스 파이프라인 강화

- **nuget-publish.yml 에 게이트 추가** — 태그 푸시 파이프라인이 빌드만 하고 **테스트 없이** 패키지를 발행했다(로컬 게이트는 절차를 지켰음을 보장하지만 파이프라인 자체가 스스로 검증해야 한다). `dotnet test`(양 TFM)·Sandbox 인수 시나리오 단계를 Pack 앞에 삽입, 런타임에 net8.0 도 설치(테스트가 멀티 TFM). 함께 3개 과잉 길이 라인 래핑·LF 정규화. 다음 태그 푸시부터 게이트가 실동작한다. 로컬 검증: YAML 파싱·단계 순서 확인, 전체 스위트 286×2·Sandbox 42 통과. — **v2.3.8(2026-09-08) 태그로 실동작 검증 완료**: CI 로그에 양 TFM 테스트 실행·게이트 통과 후 푸시 확인.

## 2026-09-08 (사이클 25) — 기능 영역: 제안 노트

- **버전 내성 스키마 제안 노트 작성** — 기능 영역의 스펙 규정 산출물 형식("Document 제안 노트에 기록")으로 `02-Architecture/Proposal-VersionTolerantSchema.md` 신설: 문제 정의(롤링 배포·위치 기반 와이어의 구조적 취약), 옵션 3종(필드 태그+Skip 권장 / 프레임 버전 / 부가 전용 규약), 마이그레이션(양쪽 형식 공존 판독기), 검증 계획(퍼저 코퍼스·신규 진단·기준선 재측정). IBufferWriter 진입은 대안 후보로 병기. major 결정 2건 PENDING.md 등록 — 코드 무변경.

## 2026-09-08 (사이클 24) — 스레드 안전성: 동시 핫패스 스트레스

- **혼합 타입 동시 왕복 스트레스 상주화** — KI-38·39 는 추론으로 고쳤지만 기능적 오염(캐시/디스패치의 타입 경계 누수 — 가장 파국적 무음 손상)을 잡는 지속 트래픽 그물이 없었다. 6스레드×2만 왕복(제네릭 진입 4모드: 기본형·참조 그래프+공유·전체 원시형 매트릭스 / object 디스패치 교대)으로 스레드별 메시지가 자기 타입·자기 값으로만 왕복함을 검증, 스레드별 고정 시드로 재현 가능. 결과: **오염 0**(x86 — ARM 순서 결함은 KI-39 추론이 담당). 테스트 285→286, Sandbox 42 통과.

## 2026-09-08 (사이클 23) — 정확성: 경계값 왕복

- **IEEE-754·decimal·char 경계값 왕복 계약 고정(39 이론)** — 값 동일성(==)이 지나치는 무음 손상 클래스를 비트 오라클로 검증: 부호 있는 0(-0.0 vs +0.0 — == 로 구분 불가), NaN 페이로드(quiet/signaling·음수 페이로드), ±∞, denormal 최소·최대, float/double MaxValue, decimal 스케일 보존(후행 0·scale 28·최대 유효숫자, GetBits 왕복), NUL 포함 문자열·서로게이트 쌍·U+FFFF. 결과: **전 패턴 비트 보존 확인**(측정된 부정 — 와이어 원시 비트 복사가 정규화 없이 유지됨을 계약화). 테스트 246→285, Sandbox 42 통과.

## 2026-09-08 (사이클 22) — 퍼저 심화

- **차등 퍼저 심화(코퍼스 3→6·변이 3→5·진입 1→2)** — NonId·그룹 요소·깊이 60 체인 시드와 다중 비트(길이 접두 동시 타격)·가비지 접미 변이 추가, 제네릭 진입 경로(이형 헤더 → KI-5 검증) 병행 압박. 6×2,000×2 변이에서 신규 위반 0 — KI-41 수정 후 경계가 심화 코퍼스에서도 유지됨을 확인(측정된 부정 결과로 기록). 테스트 246, Sandbox 42 통과.

## 2026-09-08 (2.3.7 릴리스)

- **2.3.7 릴리스** (태그 `v2.3.7`) — 패치: 퍼저 발견 신뢰 경계 교정 2건(KI-41). 런타임 디스패치 판독의 신규 객체 분기 블라인드 캐스트를 안내 `InvalidDataException` 검사로 교정(불신 헤더가 다른 등록 타입으로 라우팅될 때 원인 없는 `InvalidCastException` 방지), NonId 플래그 프레임 거부를 `InvalidCastException` → `InvalidDataException` 으로 유형 교정(와이어 내용 불법 분류 — 모니터링 소비자는 이 유형을 따라가야 함). 역직렬화 차등 퍼저 상주 회귀화. **호환 주보**: NonId 프레임 object dispatch 거부 예외 유형이 바뀌었다 — `InvalidCastException` 을 잡던 소비자는 `InvalidDataException` 으로 갱신. 커밋 `7e3cecd`. 테스트 246, Sandbox 42 통과, DS_RPC 로컬 팩 빌드+테스트 통과 후 태그 푸시.

## 2026-09-08 (사이클 21) — 신뢰 경계 퍼징

- **역직렬화 차등 퍼저 도입 + 결함 2건 발견·수정(KI-41)** — 결정적 변이(3종 프레임×1,500)로 통합 불변식 검증(깨끗한 거부 예외 유형 한정·성공 판독 멱등 왕복). iter 116: 디스패치 판독 신규 객체 분기의 블라인드 캐스트가 불신 헤더 라우팅에서 원인 없는 `InvalidCastException`(KI-34 미커버 분기) → 안내 검사로 교정. iter 291: NonId 플래그 거부가 `InvalidCastException` 오유형 → `InvalidDataException`(계약 재고정: 테스트 2·Sandbox S2·Public-API). 퍼저 상주 회귀화. 테스트 245→246, Sandbox 42 통과, DS_RPC 로컬 팩(2.3.6-ki41) 통과.

## 2026-09-08 (2.3.6 릴리스)

- **2.3.6 릴리스** (태그 `v2.3.6`) — 패치: 진단 품질·소비자 문서. 오류형 `ClassId = <error>` 표현식의 "missing 'ClassId'" 2차 오안내 제거(1차 컴파일 오류가 원인 지목)·MSGPROT005 폴백 속성명 수정(`f82b244`). README 에 게임 서버 운영 참고 섹션 추가 — `SerializePooled` 권장(측정 104B→32B)·역직렬화 신뢰 경계 계약·기준선 문서 안내; README 는 패키지에 포함되어 배포됨(`0614965`). 아티팩트 실물 감사(분석기 배치·Core 이중 TFM 검증)는 Packages.md 에 기록. 커밋 `f82b244`·`0614965`. 테스트 245, Sandbox 42 통과, DS_RPC 로컬 팩 빌드+테스트 통과 후 태그 푸시.

## 2026-09-08 (사이클 20) — 패키징·소비자 문서

- **nupkg 실물 감사(이 루프 미실시 영역)** — 2.3.5 패키지 압축 해제로 F8·F9·Packages.md 주장을 아티팩트 수준에서 검증: 분석기 `analyzers/dotnet/cs` 배치·README 포함·Core 이중 TFM(유일한 `#if` 는 ModuleInitializer 폴백이라 net6.0 자산의 존재 이유가 명확)·파사드 NS2.1 단일은 의도 — **불일치 없음**, 검증 결과를 Packages.md 에 기록.
- **README 운영 참고 섹션 추가** — 이 루프에서 확립된 소비자 계약을 NuGet 랜딩 페이지에 반영: `SerializePooled` 권장(측정 수치 104B→32B·사본 반납 1회 보장), 역직렬화 신뢰 경계 계약(불신 입력 진입 거부·깊이 상한 탈출구), 기준선 문서 안내. README 는 패키지에 포함되므로 다음 릴리스부터 소비자에게 배포됨.

## 2026-09-08 (사이클 19) — 진단 품질

- **메타데이터 감사 LOW 2건 종결(원장 잔여 실행 가능 항목 소진)** — 오류형 `ClassId = <error>`(선언되지 않은 상수)가 "missing 'ClassId'" 2차 오안내를 보태던 것을 항목 건너뛰기로 교정(컴파일러 1차 오류가 원인 지목, 회귀 테스트 1개 — CS0103 존재·오안내 부재 단언), MSGPROT005 폴백 속성명을 "MessageAttribute" 로 수정(사실상 사 경로). 테스트 244→245, Sandbox 42 통과. PENDING.md 실행 가능 항목 0.

## 2026-09-08 (2.3.5 릴리스)

- **2.3.5 릴리스** (태그 `v2.3.5`) — 패치: KI-40 힌트 이름 충돌 크래시 수정. 중첩 타입(`Ns.A+B`)과 밑줄 조인 이름의 탑레벨 타입(`Ns.A_B`)이 같은 힌트 이름을 만들어 `AddSource` 중복 예외 → **AD0001(해당 컴파일 생성 소스 전체 유실)** 를 `+` 보존으로 차단. 중첩 메시지 타입의 힌트 파일명만 변경(`Ns.A_B.g.cs` → `Ns.A+B.g.cs`), 생성 내용·와이어 불변. 커밋 `c2824f8`. 테스트 244, Sandbox 42 통과, DS_RPC 로컬 팩 빌드+테스트 통과 후 태그 푸시. 함께 포함(미릴리스였던 테스트 2건): 벤치마크 대형 컬렉션 기준선(`8a13809`), Sandbox S14 신뢰 경계 시나리오(`310c9e3`).

## 2026-09-08 (사이클 18) — 생성기 강건성

- `Known-Issues` KI-40 해결 — 메타데이터 레이어 감사(마지막 미스윕 영역)에서 발견된 유일한 크래시 결함: 힌트 이름 `+`→`_` 치환이 중첩 타입과 밑줄 이름 타입의 충돌을 만들어 AddSource 중복 예외 → AD0001(컴파일 생성 소스 전체 유실). `+` 허용으로 단사성 확보(중첩 메시지 힌트 파일명만 변경, 생성 내용 불변). 회귀 테스트 1개, 테스트 243→244, Sandbox 42 통과. — 루프 종료 시점 커밋(미릴리스, 다음 릴리스에 포함).

## 2026-09-08 (사이클 17) — 성능 영역

- **대형 컬렉션 기준선 측정(기준선 갭 잔여 1건 폐쇄)** — `List<int>` 10만(벌크 복사 경로) + `string[]` 1천(요소별 경로): 직렬화 71µs/411KB·역직렬화 134µs/448KB. 바이트 당 ~0.18ns 로 벌크 경로가 지배함을 수치로 확인, 대형 배치 송신에서 `SerializePooled` 로 결과 복사를 회피하는 안내를 수치와 함께 기록. 잔여 갭은 net8.0 대조뿐(낮은 가치로 명시). 벤치마크 시나리오 10개 전체 재측정·저장.

## 2026-09-08 (사이클 16) — 인수 조건

- **Sandbox S14 신뢰 경계 거부 시나리오 3개** — 인수 하네스가 이번 루프의 신뢰 경계 강화를 아직 고정하지 않았던 갭 폐쇄: 이형 타입 바이트 헤더 거부(KI-5)·위조 NonId 헤더 거부(KI-5 우회 시도)·규격 밖 참조 태그 즉시 거부(KI-36). 시나리오 42개 전체 통과. 함께 F10 문서-코드 불일치(시나리오 개수 38 표기 vs 실제) 수정 — 감사 원장 마이너 지적 종결.

## 2026-09-08 (사이클 15) — 성능 영역

- **기준선 갭 폐쇄(풀링 경로·참조 그래프)** — 벤치마크 3개 추가: `SerializePooledFlat`(동일 워크로드에서 byte[] 경로 104B 대비 **32B**, 속도 동급 — `SerializePooled` 권장의 수치 근거 확보), `SerializeSharedGraph`·`DeserializeSharedGraph`(깊이 5 체인 + 공유 서브트리로 백레퍼런스 강제 — 그래프 경로는 단순 메시지 대비 약 5배, 그래프 모양 설계 참고치). `Performance-Baseline.md` 표 갱신·갭 목록에서 해당 2건 제거(잔여: 대형 컬렉션·net8.0 대조).

## 2026-09-08 (2.3.4 릴리스)

- **2.3.4 릴리스** (태그 `v2.3.4`) — 패치: 스레드 안전성 2건 + 계약 고정. 델리게이트 등록 경로의 TOCTOU(검증→prefill→클레임 순서)로 같은 타입 동시 등록 시 패자의 델리게이트가 캐시에 잔류하던 결함을 클레임 선점으로 차단(KI-38), `SerializerCache<T>` 필드 volatile 화로 ARM(Unity) 지연 가시성 해소(KI-39), 제네릭 reader 제거 순서 미러링. 진입점 계약 가드 테스트 13개(직렬화 null 가드·미등록 안내·`Create(<=0)`·`FromRented`). 커밋 `8b101f6`·`c3908b7`·`2bb2eaa`. 테스트 230→243, Sandbox 38 통과, DS_RPC 로컬 팩 빌드+테스트 통과 후 태그 푸시.

## 2026-09-08 (사이클 14) — 테스트 갭 폐쇄

- **진입점 계약 가드 테스트 일괄 폐쇄(13개)** — 2026-09-08 감사 목록화 건: 직렬화 진입점 null 가드 6개(제네릭 ref-writer·byte[]·Pooled + object 3종, `ArgumentNullException`·ParamName 고정), `SerializeToWriter` 미등록 타입 안내 예외(실제 계약은 `RegisterType` 지연 경유의 `IMessageSerializable` 안내 — 테스트 작성 중 실제 메시지로 교정), `Create(0/-1/int.MinValue)` 빈 버퍼 시작→첫 쓰기 증설 왕복(3), `PooledBuffer.FromRented` 인자 검증 3개(null·길이 초과·음수). 구현은 이미 정상이라 코드 변화 없음 — 계약을 실행으로 고정. 테스트 230→243, Sandbox 38 통과. (도중 1건 오탐 메시지 가정으로 실패 — 실제 예외 경로 확인 후 교정, 전체 통과.)

## 2026-09-08 (사이클 13) — 스레드 안전성

- `Known-Issues` KI-39 해결 — `SerializerCache<T>` 복구 블록의 묶음 발행(`Volatile.Write(Serialize)`)이 같은 위치를 읽는 독자하고만 짝이 되어, `Deserialize`/`MessageId` 만 읽는 핫 경로가 ARM(Unity)에서 등록 완료 후에도 오래된 null/0 을 읽을 수 있던 지연 가시성. 캐시 필드 6개 전체 volatile 화(위치별 release/acquire 쌍) + 복구 블록 자연순 단순화. 관찰 불가결(ARM 필요)이라 메모리 모델 추론으로 인자화, 게이트는 전체 스위트·Sandbox·DS_RPC 로컬 팩(2.3.3-ki39) 통과.

## 2026-09-08 (사이클 12) — 스레드 안전성

- `Known-Issues` KI-38 해결 — 델리게이트 등록 경로의 TOCTOU(검증→prefill→클레임 순서)로 같은 타입 동시 등록 시 패자의 델리게이트가 `SerializerCache<T>` 에 잔류, 거부된 등록의 직렬화기가 조용히 실행되던 결함. 클레임 선점 후 prefill(+실패 롤백)로 교정, 제네릭 reader 제거 순서를 등록 역순으로 미러링. 회귀 테스트 2개(동시 등록 경쟁·클레임 롤백), 테스트 228→230, Sandbox 38, DS_RPC 로컬 팩(2.3.3-ki38) 통과. KI-39(캐시 복구 블록 ARM 지연 가시성, LOW) 원장 등록 — 다음 사이클 후보. 테스트 갭 4건 목록화(직렬화 null 가드·`Create(<=0)`·`FromRented` 검증 — 코드는 이미 정상, 테스트만 부재).

## 2026-09-08 (2.3.3 릴리스)

- **2.3.3 릴리스** (태그 `v2.3.3`) — 패치: 생성기 내부 구조 클러스터(2026-09-08 구조 감사 FINDING 1~5 전항목, 행동 보존). 참조 추적 방출 골격 단일 사실원화, 원시형 와이어 표 4→1 통합, 제네릭 구성 하위 기능 분리 + 충돌 상태 캡슐화, 와이어 MessageId 바이트 분해 공유 — **모두 골든 비교로 생성 바이트 불변 검증**(29개 `.g.cs` 바이트 동일). 공개 API·와이어 형식 무변화. `MessageCodeGenerator` 878→483줄. 커밋 `185f426`·`748715c`·`1da1e5b`·`967a225`. 테스트 228 유지·전체 통과, Sandbox 38 통과, DS_RPC 로컬 팩 빌드+테스트 통과 후 태그 푸시.

## 2026-09-08 (사이클 11) — 구조 영역

- **와이어 MessageId 바이트 분해 단일 사실원화** — `Method.cs` 에서 `EmitSerialize` 가 바이크하고 `EmitDeserialize` 가 검증하던 4바이트 분해를 `DecomposeWireId` 하나로 통합(구조 감사 FINDING 5, 마지막 잔여 항목). id 레이아웃 변경 시 한쪽만 고쳐 쓰는 바이트를 읽는 쪽이 거부하는 자기부정 버그 클래스 제거. **골든 비교 29개 `.g.cs` 바이트 동일**, 테스트 228 통과, Sandbox 38 통과. — 구조 감사(2026-09-08) FINDING 1~5 전항목 완료.

## 2026-09-08 (사이클 10) — 구조 영역

- **제네릭 구성 하위 기능 분리 + 충돌 상태 캡슐화** — `MessageCodeGenerator`(878줄)에서 제네릭 구성 등록 하위 기능(파싱·검증·충돌 수집·등록 캐리어 방출, ~420줄)을 `GenericConstruction.cs` 로 추출(구조 감사 FINDING 3). MSGPROT008/014/015·KI-27/31/32 규약이 하나의 단위로 찾아지고, `Generate` 는 4개 진입점 호출로만 결합. 함께 `ConstructionConflicts` 의 공개 가변 사전 4개를 비공개 필드 + 내부 뮤테이터로 캡슐화(FINDING 4) — KI-31 "실제 등록될 형태만 센다" 불변식의 사후 우회를 구조적으로 차단. **골든 비교 29개 `.g.cs` 바이트 동일**(순수 이동·행동 보존), 테스트 228 통과, Sandbox 38 통과. 잔여: FINDING 5(MessageId 바이트 베이킹 공유).

## 2026-09-08 (사이클 9) — 구조 영역

- **원시형 와이어 표 단일 사실원화** — `Member.cs` 의 4개 독립 스위치(읽기 식·쓰기 호출·고정 크기·벌크 크기)를 `PrimitiveWireTable` 하나로 통합(구조 감사 FINDING 2). 프리미티브 추가·수정이 4곳 조율이 아닌 1행 편집이 되고, 읽기·쓰기 조용한 불일치(와이어 표류) 버그 클래스가 구조적으로 불가능해진다. 불리언(패킹 불가)·decimal(20바이트 표현)·문자열(가변)은 고정/벌크 열로 의미를 명문화. **골든 비교 29개 `.g.cs` 바이트 동일**(스태시 왕복 A/B). 잔여: FINDING 3(MessageCodeGenerator SRP 분리)·4(ConstructionConflicts 캡슐화)·5(MessageId 바이트 베이킹 공유).

## 2026-09-08 (사이클 8) — 구조 영역

- **생성기 참조 추적 방출 단일 사실원화** — `Member.cs` 의 참조 추적 3경로(그래프 내부·밖 위임·런타임 디스패치) × 쓰기·판독 6곳 수작업 복제(~350줄, KI-34·KI-36 안내 메시지 문자열 3중 복제, 등록 문장 순서 이미 표류)를 골격 헬퍼 2개(`EmitTrackedReferenceWrite`·`EmitTrackedReferenceRead`) + 경로별 차이 전달 래퍼로 통합. **골든 비교로 생성 바이트 불변 검증**(Tests 27 + NetStandardFixtures 폴백 2 = 29개 `.g.cs` 바이트 동일 — 스태시 왕복 A/B 빌드). 향후 참조 프로토콜 변경(예: ReferenceKind 추가)은 6곳이 아닌 1곳 수정. 구조 감사(2026-09-08 스카우트) FINDING 1; 잔여 FINDING 2~5(원시형 스위치 표 4중 복제·MessageCodeGenerator SRP 분리·ConstructionConflicts 캡슐화·MessageId 바이트 베이킹 공유)는 다음 사이클 후보. Feature-Spec F1–F10 전수 대조: 불일치 없음(수 시나리오 개수 표기 마이너).

## 2026-09-08 (2.3.2 릴리스)

- **2.3.2 릴리스** (태그 `v2.3.2`) — 패치: 역직렬화 진입 검증 + 성능 기준선. 생성 `Deserialize(ref reader)` 가 헤더를 타입 MessageId 와 비교해 다른 타입 바이트·위조 NonId 헤더·변조 id 의 조용한 재해석을 진입에서 `InvalidDataException` 으로 거부(KI-5, 원장 최초 등록 항목 해소 — 와이어 불변, 합법 프레임 그대로 복호). 성능: 직렬화 핫 경로 기준선 최초 기록(문자열 많은 시나리오 포함 5개, `03-Reference/Performance-Baseline.md`), WriteString ASCII 사전 스캔 가설 측정 기각(+68% 회귀, 재시도 금지 근거 명시), 참조 추적 사전 초기 용량 8. 커밋 `a2eb7b9`·`a1eb829`. 테스트 224→228, Sandbox 38 통과, DS_RPC 로컬 팩 빌드+테스트 통과 후 태그 푸시.

## 2026-09-08 (사이클 7) — 성능 영역

- **성능 기준선 최초 기록** — `Test/MessageProtocol.Benchmarks` 에 문자열 많은 시나리오 2개 추가(`StringHeavyMessage` — ASCII 100자×4, 게임 서버 실제 프로파일)하고 5개 시나리오 기준선을 `03-Reference/Performance-Baseline.md` 에 최초 기록(이전까지 기록된 수치 없음).
- **측정된 부정 결과 확정** — `WriteString` ASCII 사전 스캔(정확 용량 산정) 가설을 실험해 **기각**: 144→243 ns(+68%), 이중 스캔이 회피한 Grow 비용보다 컸다. 되돌림 후 139 ns 회복. 재시도 금지 근거를 기준선 노트에 명시(SIMD 재시도는 양수 수치 동반 시에만).
- **컨텍스트 사전 초기 용량 8** — 참조 추적 승격 사전의 리사이즈(1→3→7) 제거(핫패스 감사 FINDING 3, 할당 변화 없음). 테스트 228 유지·전체 통과.

## 2026-09-08 (사이클 6)

- `Known-Issues` KI-5 해결(원장 최초 등록 항목) — 생성 `Deserialize(ref reader)` 의 헤더 무비교 skip 이 다른 타입 바이트를 조용히 재해석하던 결함. `EmitSerialize` 와 같은 MessageId 4바이트 상수를 바이크해 프레임 진입에서 비교·거부(런타임 프레임 바이트 기준 분기 유지 — 위조 NonId 헤더도 1바이트 비교로 차단). 호출 경로 전수 확인 후 적용, 수동 구현은 계약 문서로 권장화. 회귀 테스트 4개, 테스트 224→228, Sandbox 38 통과, DS_RPC 로컬 팩(`2.3.1-ki5`) 빌드+테스트(58/58) 통과.

## 2026-09-08 (2.3.1 릴리스)

- **2.3.1 릴리스** (태그 `v2.3.1`) — 패치: 역직렬화 신뢰 경계 2건. 참조 태그 바이트 3–255 를 NewObject 로 조용히 해석하던 검증 우회 차단(KI-36, 생성 판독 3경로 — 와이어 불변, 합법 프레임 그대로 복호), `PooledBuffer`(struct) 사본의 이중 `ArrayPool.Return`(다음 대여자가 남의 데이터를 봄)을 참조형 소유 홀더 공유로 원천 차단(KI-37, 공개 API 표면 불변). 짝 수정: `FromRented` 0길이 배열 풀 반납 제외, `GetSpan(음수)` 계약 예외. 커밋 `7b9f173`·`fb6e814`. 테스트 214→224(net8.0·net9.0), Sandbox 38 통과, DS_RPC 를 로컬 2.3.1 팩으로 빌드+테스트 통과 후 태그 푸시.

## 2026-09-08 (사이클 5)

- `Known-Issues` KI-37 해결 — `PooledBuffer`(struct) 사본의 독립 Dispose 상태가 이중 `ArrayPool.Return`(다음 대여자가 남의 데이터를 봄)을 허용하던 소유권 결함. 소유 상태를 참조형 `Owner` 홀더로 옮겨 사본 전체가 공유 — 반납 정확히 1회, 이후 사본 뷰는 빈 상태(공개 API 표면 불변, 하위호환). 짝 수정: `FromRented` 0길이 배열 풀 반납 제외, `GetSpan(음수)` 계약 예외 명문화. 회귀 테스트 6개, 테스트 218→224(net8.0·net9.0), Sandbox 38 통과, DS_RPC 빌드+테스트 회귀 통과. `Public-API` 사본 의미 문서화.

## 2026-09-08 (사이클 4)

- `Known-Issues` KI-36 신규 해결 — 참조 태그 바이트 3–255 가 생성 판독 코드에서 NewObject 로 조용히 해석되던 검증 우회(그래프 내부·그래프 밖 위임·런타임 디스패치 3경로). 세 `else` 앞에 `NewObject(1)` 검사 분기를 추가해 규격 밖 태그를 즉시 `InvalidDataException` 으로 거부 — 와이어 불변(합법 0/1/2 프레임은 그대로 복호). 회귀 테스트 4개(3경로 태그 3·0xFF 거부 + 정상 왕복 가드), 테스트 214→218(net8.0·net9.0), DS_RPC 빌드+테스트 회귀 통과. 병렬 서브에이전트 감사(컬렉션 가드·writer·참조 그래프 3방향)에서 발견.

## 2026-09-08 (2.3.0 릴리스)

- **2.3.0 릴리스** (태그 `v2.3.0`) — 마이너: `PooledBuffer.Empty`·`Memory`·`UnsafeArraySegment` 의 `[Obsolete(error:false)]` 마킹이 공개 API 표면 변화(경고 추가)라 patch 가 아닌 minor 로 승격. 함께 포함: 진단 중복제거 키 수식(사유·위치 포함), 생성 Deserialize 헤더 규칙 단일 사실원화(와이어 불변), 그래프 헬퍼 방출 순서 결정화, RS2007/RS2008 빌드 게이트. 커밋 `a1cad8a`·`f0353e4`·`b8971cc`·`2af21f8`·`515027c`. 테스트 212→214, Sandbox 38 통과, DS_RPC 를 로컬 2.3.0 팩으로 빌드+테스트(77/77, 경고 0) 통과 후 태그 푸시.

## 2026-09-08 (사이클 3)

- 진단 품질·구조 LOW 클러스터 — `EmitState` 진단 중복제거 키에 사유(kind)·위치 포함(같은 멤버의 MSGPROT006+MSGPROT011 동시 보고), 생성 `Deserialize` 헤더 규칙을 `MessageWireFormat.HasEmbeddedMessageId` 호출로 통일(와이어 불변), 그래프 헬퍼 방출 순서를 타입 이름 정렬로 결정화(BCL Dictionary 열거 의존 제거), `AnalyzerReleases.*.md` 파손(RS2007)을 `WarningsAsErrors` 로 게이트(재발 이력 2회).
- 죽은 API 감사 — `PooledBuffer.Empty`·`Memory`·`UnsafeArraySegment` [Obsolete] 마킹(무참조, 다음 major 제거 후보), `GetSpan` 은 DS_RPC 사용 중으로 유지(+증설 후 별칭 주의 문서화), `PatchInt32`·`Capacity` 는 테스트 사용 중으로 원장 주장 정정, `CategoryMask` 는 F2 함정 문서화로 보류.
- 정책 게이트 종결 — KI-4 파셜 순서 잔여(Known-Issues 꼬리 명문화), KI-10 증분 파이프라인(측정 기반 연기), MSGPROT012 탐지 범위 제한(F5 명문화), 솔루션 Rebuild CS0006 회피법(Packages.md), [Flags] 카테고리 함정(F2) — 원장 5건 종결.

## 2026-09-08 (2.2.1 릴리스)

- **2.2.1 릴리스** (태그 `v2.2.1`) — 모듈 로드 강건성 수정 3건을 담은 패치 릴리스: 등록 검증을 캐시 prefill 앞으로 재배치(거부된 등록의 `SerializerCache<T>` 잔류 차단, KI-11 잔존 해소), HasId id 의 NonId 플래그 조용한 반쪽 등록을 등록 시점 거부로 승격, `RegisterGenericConstruction` 발행 순서를 classId 먼저로 재배치(경쟁 시 ClassId 0 예외 제거, KI-33). 공유 백레퍼런스 판독의 블라인드 캐스트를 안내 `InvalidDataException` 으로 완화(KI-34, 와이어 무영향). 커밋 `765e30b`·`e80cb86`·`cfe7aa8`. 테스트 205→212(net8.0·net9.0), Sandbox 38 시나리오 통과, DS_RPC 를 로컬 2.2.1 팩으로 빌드+테스트(77/77) 통과 후 태그 푸시.

## 2026-09-08

- `Known-Issues` KI-11 잔존 해소·KI-33 신규 해결 — 등록 검증을 prefill 앞으로 재배치(거부된 등록의 캐시 잔류 차단)하고, HasId id 의 NonId 플래그(조용한 반쪽 등록)를 등록 시점 거부로 승격, `RegisterGenericConstruction` 발행 순서를 classId 먼저로 재배치(경쟁 시 ClassId 0 예외 제거). `Public-API` 예외 계약 갱신.
- `Known-Issues` KI-34 신규 완화 + KI-24 꼬리 갱신 — 공유 백레퍼런스 판독의 블라인드 캐스트를 실험으로 확정(`InvalidCastException`)하고 안내 `InvalidDataException` 으로 완화(와이어 무영향). 베이스 멤버 2곳의 조용한 타입 좁힘 복원은 제약으로 고정.
- `Public-API` 갭 4건 보강 — 제네릭 와이어 표면(`GenericIdHeaderSize`·`MessageFlag.Generic`), 속성 표 `GenericMessageAttribute` 행, `RegisterGenericConstruction<T>`·`GetGenericClassId<T>`, `DeserializeFromReader(ref MessageBufferReader)`.

## 2026-09-07 (2.2.0 릴리스)

- **2.2.0 릴리스** (태그 `v2.2.0`) — 신규 진단 규칙 추가(`MSGPROT015` 제네릭 구성 런타임 키 중복)와 디스패치·그래프 밖 위임 멤버의 공유 참조 복원(KI-9)을 포함하는 마이너 릴리스. 2.1.0 이후 3 커밋: `9b9e6b1`(MSGPROT015 컴파일 승격), `ab4053f`(공유 참조 백레퍼런스 복원 — 혼합 버전 피어 주의: 디스패치 멤버 위치의 백레퍼런스는 2.2.0 생성 코드부터 발생하므로 공유 참조 그래프를 주고받는 피어는 양측 재생성 필요), `edc33ee`(문서 정리). 테스트 205개(net8.0·net9.0)·Sandbox 38 시나리오 전체 통과. `Packages.md` 버전 기준 2.2.0 으로 갱신(2.1.0 때 갱신이 누락돼 2.0.0 으로 정체였던 것을 함께 수정).

## 2026-09-07 (추가)

- `Known-Issues` KI-32 신규·해결 — 서로 다른 제네릭 선언의 (MessageId, ClassId) 런타임 키 충돌을 `MSGPROT015` 로 컴파일 승격(모듈 로드 `TypeInitializationException` 예방). `Feature-Spec` F2 유일성 규칙(제네릭 런타임 키 담당 진단 분리)·F5 진단 목록(MSGPROT015) 갱신.
- `Known-Issues` KI-9 해소 — 런타임 디스패치 멤버(`T`·추상 메시지 타입)·그래프 밖 위임 멤버를 통한 공유 참조가 호출측 참조 추적 컨텍스트로 백레퍼런스 기록되어 참조 동일성 복원(와이어는 기존 참조 인코딩 재사용). 잔존 제약(프레임 경계 공유·혼합 버전 피어)은 KI-9 상세로 명문화. KI-25 꼬리 종결 갱신. `Feature-Spec` F3 세 경로 설명·범위 밖 제약 갱신.
- 탑승 LOW 정리 — `Known-Issues` 도입부 통과 기준선을 실측치(테스트 205개·Sandbox 38 시나리오)로 갱신, `AGENTS.md` 문서동기화 트리거에서 존재하지 않는 `Examples/`·`TemplateSource/` 제거, `Feature-Spec` F10 에서 존재하지 않는 'Standalone round-trip 콘솔 샘플' 정정(`Sandbox` 가 실행 검증을 담당).

## 2026-09-07

- **2.1.0 릴리스** (태그 `v2.1.0`) — v2.0.0 이후 26 커밋의 수정을 반영한 유지보수 릴리스. 코드 변경 없음, `Source/Directory.Build.props` 버전만 승격. 주요 포함 내용: 제네릭 구성 관련 수정(ClassId 범위 컴파일 타임 검증 `c60e0df`, 제네릭 구성 헬퍼 이름 충돌(CS0111) 방지 `6629f54`, 고유 접미사 공유 `88d78cd`, 직렬화기 캐시 회복 가능화 `76dc232`), 와이어 안전(중첩 깊이 상한 `01deafd`·`d6bd38a`, UTF-8 엄격 검증 `86859e1`, 음수 접두사·Skip/Advance 거부 `85c9e31`·`d8b75ef`, WriteString 버퍼 long 산술 `93831a8`), 생성기 진단(MSGPROT010/011 `98947ce`, 파생 멤버 유실 경고 MSGPROT012 `09155d9`, 중복 와이어 MessageId MSGPROT013·014 승격 `eb80aa9`·`7341873`), 참조 추적 null 거부(KI-30 `42ed369`), List 선할당 가드 `db86d60`, 인덱서 제외 `dffc137`, abstract 멤버 런타임 디스패치 `6cffea3`, 결정론적 생성(이름 스코핑 `a5e1da2`, 멤버 순서 고정 `b1b6e6f`, 컬렉션 스냅샷 `13dc4af`), netstandard2.1 폴백 경로 테스트 `6292ef9`, 생성 텍스트 안정성 고정 `36ebda9`. 테스트 197(net8.0·net9.0) 전체 통과 확인 후 태그 푸시 → CI(`nuget-publish.yml`)가 2.1.0 패키지 세 개를 게시. 소비 측 동기: DS_RPC 제네릭 프로시저 기능이 GenericMessage 다중 구성 선언에 직접 의존.

## 2026-09-05

- KI-31 해결 (KI-8 작업 중 발견) — **동일 와이어 MessageId 충돌이 모듈 로드 실패로만 드러나던** 사각지대: `[StandaloneMessage(7)]` 두 개처럼 id 를 복사해 붙여도 충돌은 모듈 이니셜라이저의 `_registeredMessageIds` 에서만 발견되어 `InvalidOperationException: Message type with ID … is already registered by '…'` → `TypeInitializationException`(**어셈블리 로드 실패**)이 됐고, 제네릭 구성의 (MessageId, ClassId) 충돌만 MSGPROT008 로 승격돼 있던 비대칭이었다. 컴파일 전체에서 **실제로 등록될 형태**만 골라(`TryGetRegisteredWireMessageId`: 제네릭 선언·NonId·partial 아님·기본 생성 불가·abstract 그룹 루트·MSGPROT005/013 거부 대상 제외) 조립된 ID 별 소유자를 모아(`ConstructionConflicts.MessageIdOwners`) 새 진단 **`MSGPROT014`(Error)** 로 각 타입에 보고·생성 건너뜀 — 메시지에 16진 와이어 ID 와 상대 타입 정규 이름을 실어 원인을 가리키게 했다. 부수: `TypeMetadata.Members` 를 지연 계산으로 전환(속성만 필요한 컴파일 전체 패스에서 후보 전부의 멤버 순회를 하지 않음 — KI-10 측정에서 남은 비용으로 지목된 생성기 CPU 에도 유리). 회귀 테스트 4개(동일 id 두 메시지 + 역방향 가드 3: 카테고리 다르면 무충돌·제네릭은 ClassId 다르면 공존·abstract 루트 제외), 이빨 확인: 게이트 무력화 돌연변이에서 1/4 실패. **지난 턴 KI-8 테스트가 이 변경의 연쇄 오탐(이미 거부될 타입을 소유자로 세어 문제없는 상대까지 차단)을 잡아냈고, 테스트를 약화시키지 않고 게이트를 고쳤다.** 테스트 193→197(net8.0·net9.0), 프로젝트별 클린 리빌드 6/6 경고 0·오류 0, Sandbox 전체 통과. `AnalyzerReleases.Unshipped.md` MSGPROT014 등록(마크다운 자동 서식이 구분 행을 다시 망가뜨려 RS2007 함정 재발 → sed 로 복구 후 무결성 확인), `Known-Issues` KI-31 섹션 추가, `Feature-Spec` F2 MessageId 유일성·F5 MSGPROT014 명문화. 남은 꼬리: 서로 다른 두 제네릭 선언이 같은 MessageId 값 + 같은 ClassId 를 쓰면 런타임 키가 충돌하는데 `CollectConstructionConflicts` 키는 (선언, ClassId) 라 못 잡는다 — 원장 신규 등록.
- KI-8 해결 — 범위 밖 `MessageCategory` 값이 `(byte)(value & 0x0F)` 로 **조용히 마스킹**되던 결함(`MessageCategoryAttribute` 에는 `GenericMessageAttribute.ClassId` 에 있는 검증이 없었다): `TypeMetadataValidator.TryValidateCategoryRange`(상한 = `MessageWireFormat.NibbleMask`) + 새 진단 **`MSGPROT013`(Error)** 로 컴파일 승격, 생성 건너뜀. 실험 검증(저장소 밖 소비자 프로젝트): `[StandaloneMessage(7)] [MessageCategory((MessageCategory)99)]` 와 `[StandaloneMessage(7)] [MessageCategory(Category3)]` 가 99 & 0x0F = 3 이라 **동일 와이어 MessageId 0x23000007** 을 만들고 모듈 로드 시 `InvalidOperationException: Message type with ID 587202567 is already registered by '…'` 로 **어셈블리 로드 실패**(TypeInitializationException) — 오류 메시지는 상대 타입만 지목하고 원인(카테고리 99)은 가리켰다. 회귀 테스트 6케이스(16·99·255 거부 + 실험 재현 시나리오 + 역방향 가드 Category0→`0x20`·Category15→`0x2F` 헤더 니블 확인), 이빨 확인: 상한 무력화 돌연변이에서 4/6 실패(역방향 가드 2개는 양쪽 통과). 신규 규칙 `AnalyzerReleases.Unshipped.md` 등록(KI-12 규약, sed 편집 후 구분 행 무결성 확인), RS1032(다문장 마침표) 한 번 더 밟아 수정. 테스트 187→193(net8.0·net9.0), 프로젝트별 클린 리빌드 6/6 경고 0·오류 0, Sandbox 전체 통과. `Known-Issues` KI-8 해결 섹션 승격, `Feature-Spec` F2 카테고리 범위·`[Flags]` 조합 함정(`Category1|Category4` = 5)·F5 MSGPROT013 명문화. 남은 꼬리: 동일 와이어 MessageId 를 가진 두 메시지 타입에 대한 컴파일 진단 부재(id 복사만 해도 같은 모듈 로드 실패) — 원장 신규 등록.
- KI-7 해결 — `MessageBufferWriter` 의 버퍼 산술·경계 3건: ① `EnsureCapacity` 의 `_position + additional` 을 **long 비교**로(int 합산이 GB 급 요구에서 음수 오버플로 → 증설 가드 거짓 통과 → 원인을 가리는 `AsSpan`·`CopyTo` 예외; 감사 원장 LOW 동일 항목). ② `Grow` 의 `Math.Max(_buffer.Length * 2, required)` 를 long 산술 + 배열 상한 clamp 로 교체하고 internal 헬퍼 `ComputeGrowCapacity` 로 분리 — 버퍼가 1GB 를 넘으면 배증값이 음수(`1_500_000_000 * 2 = -1_294_967_296`, 소비자 프로세스에서 확인)가 되어 매 증설이 **여유 없는 정확 요구량 대여 + 전체 복사**로 퇴보(성장 비용 제곱, 그 크기면 풀링도 안 됨)하던 것 차단. 페이로드 상한 `0X7FEFFFFF`(약 2.1GB)는 `WriteString` 이 지원하는 범위(KI-22)라 실제 회귀. 상한 초과 요구는 할당 시도 없이 `InvalidOperationException`(정확한 바이트 수 안내) — 수정 전 `EnsureCapacity(int.MaxValue)` 는 2GB 할당을 시도해 `OutOfMemoryException`. ③ `PatchInt32` 가 오프셋을 **기록된 구간**(`0 .. Length-4`)으로 검증 — 수정 전 `Length=4` 인 writer 에 `PatchInt32(60)` 이 수용되어 대여 배열의 미기록 바이트에 썼고(그 배열은 풀로 반환), 빈 writer·음수 오프셋도 내부 `ArgumentException` 으로 모호하게 실패했다. 회귀 테스트 15개(케이스, `WriterGrowthTests` — KI-22 의 `GetStringBufferRequirement` 와 같은 internal 헬퍼 검증 패턴, `ref struct` 라 람다 포획이 안 되어 `ref` 인자 헬퍼로 예외 관찰), 이빨 확인: 헬퍼를 수정 전 int 산술로 되돌리는 돌연변이에서 1/15 실패. 테스트 172→187(net8.0·net9.0), 프로젝트별 클린 리빌드 6/6 경고 0·오류 0, Sandbox 전체 통과. `Known-Issues` KI-7 해결 섹션 승격(잠재 결함 표에서 이동), `Public-API` writer 버퍼 계약·`Feature-Spec` F7 성장 계약 명문화.
- KI-10 측정·고정 (수정 아님 — 근거 기반 연기 결정) — 증분 파이프라인을 `GeneratorDriverOptions(trackIncrementalSteps: true)` 로 관측해 "편집마다 전체 재방출" 이라는 막연한 성능 주장을 숫자로 바꿨다. 무관한 편집(비메시지 클래스 본문 한 줄) 후 **생성 텍스트는 파일별 완전 동일**(7,571자, 2개 파일)하지만 `Compilation` 스텝이 항상 `Modified`, `result_ForAttributeWithMetadataName` 이 `Modified, Modified`(transform 출력 = 컴파일별 새 `INamedTypeSymbol` 인스턴스)라 **`SourceOutput` 은 `Modified`** — 즉 생성기 본문은 매 편집 재실행된다. 대신 Roslyn 이 출력 `SourceText` 를 비교하므로 **생성 트리 교체·재컴파일(비싼 쪽)은 이미 차단**돼 있고, 그 성질을 보장하는 것이 KI-3 였음이 확인됐다. 남은 비용은 편집당 생성기 CPU(후보 전체의 `TypeMetadata`·`SerializationGraph`·문자열 방출)뿐이고, 근본 해결은 transform 출력을 값 동등 스냅샷 모델로 바꾸고 출력 스텝의 `Compilation` 의존을 제거하는 대규모 재작성(이미터 전체가 `ISymbol` 소비)이라 **측정 근거로 연기**한다. 신규 회귀 테스트 1개(드라이버 수준 `무관한_편집에도_생성_파일별_텍스트는_변하지_않는다` — 힌트 이름별 텍스트 동일 + vacuous 방지 단언) — **이빨 확인**: KI-3 의 두 파일(`EmitState.cs`·`Member.cs`)만 `02824c2` 상태로 되돌리자 이 테스트 실패(1/1), 복원 후 통과. 테스트 171→172(net8.0·net9.0), 클린 리빌드 경고 0·오류 0, Sandbox 전체 통과. `Known-Issues` KI-10 행을 측정 결과로 교체 + "KI-10 측정 기록" 섹션 신설(스텝별 reason 표·해석·연기 근거), `Feature-Spec` F5 측정 결과 반영.
- KI-30 해결 — 참조 추적 컨텍스트의 `_firstObject is null` 센티널 결함: `RegisterObject(null)` 이 **id 1 을 발급하고도 슬롯을 채우지 않아** 이은 객체 등록도 id 1 을 받고(실험 확인: 쓰기·읽기 양쪽 `null → 1, real → 1`), 읽기 쪽에서는 `_objects[1]` 덮어쓰기로 `GetObject(1)` 이 백레퍼런스를 **다른 인스턴스**로 돌려줬다 — 예외 없는 조용한 객체 그래프 손상. 생성 코드는 `is null` 을 먼저 보지만 세 메서드는 모두 **공개 API** 라 수동 구현자가 밟을 수 있었고 계약은 어디에도 적혀 있지 않았다. `RegisterObject`·`TryGetObjectId`·`RegisterNewObject` 가 null 을 `ArgumentNullException` 으로 거부(공용 `ThrowNullReferenceValue`, `[DoesNotReturn]` — 이 주석이 없으면 가드 뒤에도 nullable 흐름 분석이 maybe-null 로 봐서 CS8601·CS8604 20건이 남). sentinel 구조는 유지 — null 이 못 들어가면 모호성이 사라지므로 첫 슬롯 최적화(Dictionary 지연 할당)를 지킬 수 있다. 회귀 테스트 5개(null 거부 3 · 거부 후 상태 오염 없음 · 정상 경로 id 1·2·3/승격/`GetObject` 동일 인스턴스 고정), 이빨 확인: `Contexts.cs` 만 되돌리자 4/5 실패. 테스트 166→171(net8.0·net9.0), 클린 리빌드 경고 0·오류 0, Sandbox 전체 통과. `Public-API` 참조 추적 계약(수동 구현 필수) 명문화로 "수동 구현 계약이 SerializeContext·DeserializeContext·ReferenceKind 미언급" 원장 MEDIUM 도 함께 종료, `Feature-Spec` F3 순환 참조 행 갱신, `Known-Issues` KI-30 해결 섹션 추가.
- KI-29 부분 해결 — 파생 메시지 타입이 있는 **구체** 메시지 베이스를 멤버 정적 타입으로 쓰면 선언 타입 기준으로 직렬화되어 파생 멤버가 예외·진단 없이 유실되던 형태(실험 확인: `EventBase` 멤버에 `LoginEvent` 대입 → 13바이트 프레임 성공, `User` 미기록, 복원 타입 `EventBase`)를 새 경고 진단 **`MSGPROT012`(Warning)** 로 가시화. 컴파일 전체에서 "파생 메시지 타입이 있는 non-abstract 메시지 타입" 집합을 한 번 구해(`CollectPolymorphicMessageBases`), 생성 성공한 메시지의 와이어 멤버(상속 포함·컬렉션은 요소 타입)를 검사(`ReportPolymorphicMembers`) — 생성은 막지 않으며(베이스 필드만 보내는 설계도 유효) `#pragma warning disable MSGPROT012` 로 억제 가능, 안내 문구는 해결책 3가지(베이스 `abstract` 선언 → KI-24 디스패치 · 구체 요소 타입으로 선언 · `Serialize(object)` 전송)를 제시. 추상 베이스는 제외, 타 어셈블리 전용 파생은 미보고(한계 명시). 신규 규칙이라 `AnalyzerReleases.Unshipped.md` 에 행 추가(KI-12 규약). 회귀 테스트 5개(드라이버 4 + 현재 동작 고정 실행 테스트 1) — 역방향 가드 2개 포함(추상 루트 멤버·파생 없는 구체 타입 멤버는 경고 없음). 테스트 161→166(net8.0·net9.0), 클린 리빌드 경고 0·오류 0, Sandbox 전체 통과. **손실 자체는 와이어 형식 변경(기존 피어 호환 파괴)이 필요해 감사 원장 HIGH 로 열린 채 유지**. 부수: 진단 메시지 규칙 RS1032(다중 문장은 마침표로 끝나야 함) 준수, `?`(nullable 주석)가 "'EventBase?' 를 abstract 로 선언하라" 처럼 읽히던 문구 정리, 마크다운 자동 서식이 `AnalyzerReleases.Unshipped.md` 구분 행을 망가뜨려 RS2007 을 유발한 함정 재확인·복구. `Known-Issues` KI-29 섹션 추가, `Feature-Spec` F3·F5 명문화.
- KI-3 해결 — 생성 코드의 비결정성 제거: 로컬 이름(`__item3`·`__coll1`·`__refKind7` …) 번호가 **컴파일러 프로세스 전역 정적 카운터**(`_uniqueIdCounter` + `Interlocked`)에서 나와, 같은 소스라도 그 프로세스가 이전에 몇 개의 메시지를 이미트했는지에 따라 **동일 입력 → 다른 출력**이 됐다. 그 결과 Roslyn 의 생성 출력 비교가 매번 깨져 무관한 편집에도 생성 트리가 교체·재컴파일되고(증분 빌드 이점 상실), 빌드 재현성·생성 코드 감사 diff 가 흔들렸다. 번호를 이미트 단위 상태인 `EmitState.NextUniqueId()` 로 옮기고(`TryEmit` 이 타입별로 새 상태 생성), 번호를 쓰는데 `state` 를 받지 않던 헬퍼 6개에 전달하도록 정리 — 전역 상태가 사라지면서 `Interlocked`·`using System.Threading;` 도 함께 제거(이미트는 타입별 단일 스레드). 회귀 테스트 1개(A→B→A→B 두 번씩 이미트 후 A₁==A₂·B₁==B₂, vacuous 방지를 위해 번호 사용 로컬 5종 존재 먼저 확인) — 이빨 확인: 이미터·EmitState 만 되돌리자 실패. 부수 증거: 클린 리빌드 2회의 생성 텍스트 전체 md5 동일. 테스트 160→161(net8.0·net9.0), Sandbox 전체 통과, 클린 리빌드 경고 0·오류 0. `Known-Issues` KI-3 해결 섹션 승격(잠재 결함 표에서 이동), `Feature-Spec` F5 결정적 생성 텍스트 명문화. 남은 꼬리: 헬퍼 방출 순서의 `Dictionary.Values` 의존(원장 LOW).
- KI-28 해결 — `GetStaticHidingModifier` 가 베이스의 **메시지 속성 유무**만으로 `new` 를 결정해, 상속 전용이라 정적 계약을 방출하지 않는 abstract `[GroupRootMessage]` 의 파생 요소마다 **CS0109** 가 뜨던 결함: 소스 베이스는 `IsPartial && IsConstructibleMessageType`(= 생성기가 실제로 방출하는 조건)일 때만 `new` 를 붙이고, 메타데이터(다른 어셈블리) 베이스는 판정 불가라 기존대로 유지(내리면 CS0108/CS0114 로 역전). `Define.cs`·`Method.cs` 에 복제돼 있던 동일 함수 2벌을 이미터 공용 헬퍼로 통합하고, 판정 근거(`IsPartial`·`IsConstructibleMessageType`)를 `internal` 승격해 생성 거부 조건과 한 사실 출처를 공유. 효과: 클린 리빌드(`-t:Rebuild`) 기준 저장소 **CS0109 64건 → 0건** — 증분 빌드에서는 컴파일이 건너뛰어져 보이지 않던 경고(KI-12 와 같은 함정)이며 `TreatWarningsAsErrors` 소비자에서는 빌드 실패가 된다. 회귀 테스트 2개(추상 루트 파생 `new` 미방출 + 역방향 가드로 구체 루트 파생 `new` 유지), 이빨 확인: 옛 규칙 돌연변이에서 1/2 실패. 테스트 158→160(net8.0·net9.0), Sandbox 전체 통과, Release 클린 리빌드 경고 0·오류 0. `Known-Issues` KI-28 해결 섹션 추가(검증 습관 교정: 빌드 경고 주장은 `-t:Rebuild` 로).
- 폴백 생성 코드 실행 검증 추가 — 신규 프로젝트 `Test/MessageProtocol.NetStandardFixtures`(**netstandard2.1** = Unity 호환 프로필, 솔루션 등록·Tests 가 참조): 이 TFM 에는 `CollectionsMarshal` 이 없어 생성기가 `List<T>` 고속 경로 대신 폴백 변형(인덱서 루프)을 방출하는데, Tests 는 net8.0/net9.0 라 항상 고속 경로만 실행되어 폴백 코드는 지금까지 **생성 텍스트 단언에만** 의존했다(KI-17 가드·KI-26 스냅샷 모두 해당). 픽스처 `FallbackCollections`(List 고정/가변·IList·배열 가변/고정 5형태)·`FallbackNode`(자기참조 + 중첩 컬렉션)로 `NetStandardFallbackTests` 6개가 폴백 경로를 실행으로 검증 — 컬렉션 5형태 왕복, null·빈 컬렉션 규약, **KI-17 폴백 벌크 할당 가드 실행**(악성 길이 접두 → `EndOfStreamException`), **KI-25 쓰기 깊이 가드 실행**(64 초과 체인 → `InvalidOperationException`, 10단계는 정상 왕복), **KI-14 읽기 깊이 가드 실행**(writer 상한만 올려 만든 100단계 프레임을 기본 reader 가 거부, 양쪽 상한을 올리면 복호), 그리고 픽스처 어셈블리의 TFM 자체를 고정(`.NETStandard,Version=v2.1` — retarget 으로 커버리지가 조용히 사라지는 것 차단). 생성 코드 확인: 해당 어셈블리의 `.g.cs` 에 `CollectionsMarshal` 0건, `var __coll`/`int __count` 스냅샷·`(long)__c * 4 > reader.Remaining` 가드 존재. 테스트 152→158(net8.0·net9.0). `CONTEXT`·`README`·`Feature-Spec` F10 검증 산출물 갱신.
- 부수 확인(다음 작업으로 이관): 클린 리빌드(`-t:Rebuild`) 기준 **CS0109 경고 64건** — abstract `[GroupRootMessage]` 의 파생 요소마다 `new` 수식어 6개가 붙는데 그 베이스는 상속 전용이라 정적 멤버를 방출하지 않는다(`GetStaticHidingModifier` 가 실제 방출 여부가 아니라 베이스의 속성만 본다). 증분 빌드에서는 컴파일이 건너뛰어져 보이지 않으며, `TreatWarningsAsErrors` 소비자에서는 빌드 실패가 된다.
- KI-27 해결 — `[GenericMessage(typeof(구성), ClassId = n)]` 의 **상한 미검증**: `ValidateConstructionEntries` 가 `n == 0`(누락)만 거부해 2^24 이상 값이 진단 없이 생성기를 통과하고, 생성된 등록 캐리어가 `[ModuleInitializer]` 안에서 `RegisterGenericConstruction` 의 `ArgumentOutOfRangeException` 을 터뜨려 CLR 이 `TypeInitializationException`(**모듈 로드 실패**)으로 감쌌다 — 속성 값 오타 한 자리의 증상이 "어셈블리 로드 실패"로 나타나고 원인 단서는 없는 형태. ClassId 는 MessageId 와 같은 3바이트 와이어 슬롯이므로 `classId > TypeMetadata.MaxMessageAttributeValue`(2^24-1) 검증을 추가해 기존 `MSGPROT008` 사유로 승격(새 진단 ID 없음 → 분석기 릴리스 추적 파일 변경 없음), 누락 안내 메시지의 하드코딩 `16777215` 도 상수로 교체. 런타임 검증 2중 방어는 유지. 회귀 테스트 4개(케이스) — 2^24·`uint.MaxValue` 거부(진단 보고·등록 캐리어 미방출·컴파일 오류 0) + 역방향 가드로 경계값 1·2^24-1 허용(과잉 차단 방지), 이빨 확인: 수정 전 거부 케이스 2개 실패·경계 케이스 통과. 테스트 148→152(net8.0·net9.0), Sandbox 전체 통과(38 체크), Release 빌드 경고 0·오류 0. `Known-Issues` KI-27 해결 섹션 추가, `Feature-Spec` F2 ClassId 범위·F5 MSGPROT008 사유 목록 갱신.
- KI-26 해결 — 생성 컬렉션 쓰기 루프가 멤버 표현식을 요소마다 재평가하던 문제: 배열·`List<T>`·`IList<T>` 쓰기 템플릿 6변형 모두가 멤버를 **한 번만** 평가해 로컬로 스냅샷하고(`__arr`/`__coll`/`__list` → `__count`/`__span`) null 판정도 그 로컬로 한다. 효과는 두 가지 — ① 비용: 게터 호출이 요소 N개당 **2N+2회 → 1회**(`IList<T>` 는 인터페이스 `Count` 호출도 루프에서 사라짐), 특히 `CollectionsMarshal` 이 없는 **Unity/netstandard2.1** 의 `List<T>`·`IList<T>` 경로에 해당(기존에는 `CollectionsMarshal` 있는 `List<T>` 만 스냅샷). ② 일관성: 길이 접두와 요소가 서로 다른 평가에서 나오지 않으므로 계산형 프로퍼티(`=> Build()`)의 프레임 자기모순·두 번째 평가 null 시 `else` 분기 NRE(TOCTOU) 차단. 회귀 테스트 4개 — 실행 2개(`CollectionSnapshotTests`, 게터 호출 수 픽스처 `SnapshotCollectionMessage`)+생성 텍스트 2개(`hasCollectionsMarshal` false/true Theory), 이빨 확인: 이미터만 되돌리자 3/4 실패. 테스트 144→148(net8.0·net9.0), Sandbox 전체 통과(38 체크), Release 빌드 경고 0·오류 0. `Known-Issues` KI-26 해결 섹션 추가, `Feature-Spec` F7 컬렉션 스냅샷 계약 명문화.
- KI-4 해결 — 와이어 페이로드 멤버 순서를 `Dictionary.Values` 열거(BCL 구현 세부 — 삽입 순서는 규약이 아님)에서 명시적 규칙으로 옮기고, 이미터·그래프에 **복제**되어 있던 동일 병합 로직(19줄 ×2)을 `TypeMetadata.GetWireMembers` 하나로 통합(호출부 5곳 — 페이로드 기록·populate·고정 크기 합산·그래프 수집). 규칙: 베이스 체인 루트 쪽부터 선언 순서, 파생의 그림자 제거 멤버는 **베이스 위치 유지 + 파생 심볼**(와이어 형식이라 기존 동작 바이트 단위 보존). 고정 테스트 2개(루트 베이스+그림자 제거 순서·중첩 페이로드 헬퍼 순서) — 이빨 확인: 결과를 뒤집는 돌연변이에서 2/2 실패, 복원 후 144/144. 테스트 142→144(net8.0·net9.0), Sandbox 전체 통과, Release 빌드 경고 0·오류 0. `Known-Issues` KI-4 해결 섹션 승격(잠재 결함 표에서 이동), `Feature-Spec` F3 와이어 멤버 순서 규칙 명문화. 남은 꼬리: `partial` 이 여러 파일로 갈라질 때 한 타입 내부 멤버 순서가 Roslyn 파트(구문 트리) 순서 = 와이어 정책 결정 필요로 별도 추적.
- KI-11 해결 — 등록 캐시(`SerializerCache<T>`)가 영구 오염되던 두 형태 차단. ① cctor 비던짐: 리플렉션 실패 시 null 로 남기고 사용·등록 지점에서 `ThrowMissingSerialize<T>()` 가 안내 예외를 던짐(CLR 이 타입별로 영구 캐싱하는 `TypeInitializationException` 제거 — 실험: 수정 전 회귀 테스트에서 16건 관측). ② `readonly` 해제 + `PrefillSerializerCache` 의 **사후 복구**: 등록 전 조기 접근으로 cctor 가 먼저 돌았더라도(`Serialize is null`) 델리게이트 등록이 캐시를 직접 채움 — 중복 등록이 델리게이트를 조용히 갈아끼우는 불일치는 만들지 않음. ③ 발행 순서: Prefill 홀더 `IsSet` 을 `volatile`(release store)로, 복구 경로는 핫 경로가 먼저 읽는 `Serialize` 를 `Volatile.Write` 로 마지막에 — 동시 cctor 가 찢어진 상태(델리게이트 null)를 고정하는 것 차단(Unity ARM store-store 재배열 대응). 부수: object dispatch 델리게이트의 캐시 직접 호출(`!`)을 공용 `Serialize<T>`·`Deserialize<T>` 경유로 교체(NRE → 안내 예외). 회귀 테스트 4개(`SerializerCacheTests` + 픽스처 `UnregisteredContractMessage`·`LateBoundMessage`) — 수정 전 3개 실패 확인, 역방향 가드(수동 구현 리플렉션 등록·왕복 불변) 포함. 테스트 138→142(net8.0·net9.0), Sandbox 전체 통과, Release 빌드 경고 0·오류 0. `Known-Issues` KI-11 해결 섹션 승격(잠재 결함 표에서 이동)·KI-9 행 갱신(순환 스택 오버플로는 KI-25 가드가 담당), `Feature-Spec` F6 등록 캐시 규약, `Public-API` 예외 계약 명문화. 남은 꼬리: 거부된 등록의 Prefill 잔존(`MessageId`·`HasId`)은 원장 MEDIUM 으로 별도 추적.
- KI-25 해결 — 쓰기 측 중첩 재귀에 깊이 상한 도입(KI-14 읽기 가드와 대칭): `MessageBufferWriter` 가 `EnterNestedObject`(상한 도달 시 `InvalidOperationException` — writer 쪽 한계 위반은 호출자 데이터 문제라 reader 의 `InvalidDataException` 과 구분)·`LeaveNestedObject`(0 아래 클램프)·`MaxNestingDepth`·`NestingDepth` 를 노출하고, 기본 상한 `MessageBufferWriter.DefaultMaxNestingDepth` 는 **reader 상한을 참조**해 구조적으로 동일하게 고정(기본 설정으로 쓴 것은 기본 설정으로 읽힌다). 계상 지점은 생성기 방출 2곳(그래프 내부 중첩 객체 기록·그래프 밖 메시지 위임) + 런타임 경유 지점 `MessageSerializer.SerializeToWriter`(타입 매개변수·추상 메시지 멤버·수동 구현, `try/finally`), 상한 상향 탈출구 `Create(initialCapacity, maxNestingDepth)`. 실험 검증: 저장소 밖 소비자 프로젝트에서 수정 전 **20,000노드 자기참조 연결 리스트 `Serialize` 와 디스패치 멤버 순환 그래프(`batch.Head = new WrapCommand { Inner = batch }`)가 모두 `Stack overflow.` 로 프로세스 사망**(exit 127, catch 불가, 10,000노드는 생존) → 수정 후 20,000·100,000노드·순환 세 경우 모두 `InvalidOperationException` catch·프로세스 생존(exit 0). 부수적으로 KI-14 이후의 **송수신 비대칭**(수신은 64 초과 거부, 송신은 무제한 기록)이 사라져 원인 추적이 송신 측에서 끝난다. 회귀 테스트 9개(케이스, `NestingDepthTests` 쓰기 섹션 + 순환 픽스처 `WrapCommand`(130)). 테스트 129→138(net8.0·net9.0), Sandbox 전체 통과(38 체크), Release 빌드 경고 0·오류 0. `Known-Issues` KI-25 해결 섹션 추가, `Feature-Spec` F3(양방향 가드)·F7, `Public-API` writer 중첩 깊이 계약 명문화.
- KI-24 해결 — 추상 메시지 타입 멤버가 **무진단 CS0117** 생성 코드를 내던 결함: `abstract [GroupRootMessage]`(상속 전용이라 생성기가 의도적으로 정적 멤버를 만들지 않음)를 멤버로 쓰면 `AbstractEvent.Serialize(…)` 위임 코드가 방출되어 소비자 빌드가 깨졌다. 생성기가 멤버 타입 `IsAbstract` 를 봐서 추상 메시지 멤버에는 정적 위임 대신 **런타임 메시지 디스패치**(`SerializeToWriter`·`DeserializeFromReader`, `T` 멤버와 공용 — 이미터 `EmitRuntimeDispatch*` 개명)를 방출하므로, 구체 요소의 헤더가 실려 수신 측이 **구체 타입과 파생 멤버를 그대로 복원**한다(다형 멤버 지원 + 베이스 페이로드로 쓸 때의 파생 필드 유실 차단). 실험 검증: GeneratorDriver 로 수정 전 생성기 진단 0건·`CS0117` 2건 확인, 이미터만 되돌려 테스트 빌드가 깨지는 것(회귀 테스트 이빨)도 확인. 회귀 테스트 5개(생성기 2 — 역방향 가드 포함, 런타임 3)·픽스처 `AbstractCommand` 계열, Sandbox S13(3체크). 테스트 124→129(net8.0·net9.0), Sandbox 전체 통과(38 체크), Release 빌드 경고 0·오류 0. `Known-Issues` KI-24 해결 섹션 추가, `Feature-Spec` F3 메시지 타입 멤버 3경로(그래프 내부 · 그래프 밖 구체 위임 · 추상 디스패치)와 백레퍼런스 미추적 제약 명문화. 남은 꼬리(구체 베이스 타입 멤버의 파생 필드 유실)는 원장 HIGH 로 별도 추적.
- KI-14 해결 — 중첩 객체 역직렬화 재귀에 깊이 상한 도입: `MessageBufferReader` 가 `EnterNestedObject`·`LeaveNestedObject`·`MaxNestingDepth`·`NestingDepth`(기본 상한 `DefaultMaxNestingDepth = 64`)를 노출하고, 생성기가 재귀 지점 2곳(그래프 내부 중첩 객체 판독·그래프 밖 메시지 위임)에서 쌍을 방출하며, 런타임 경유 지점 `MessageSerializer.DeserializeFromReader`(타입 매개변수 멤버·외부 호출자 재귀)는 `try/finally` 로 자체 계상 — 상한 초과 시 `InvalidDataException`. 깊은 합법 그래프용 탈출구는 reader 단위 상한 `new MessageBufferReader(buffer, maxNestingDepth)`. 실험 검증: 소비자 프로젝트에서 자기참조 멤버 1개 메시지의 **20,005바이트 적대 프레임이 `Stack overflow.`(exit 127, catch 불가)로 프로세스를 죽이던 것**이 수정 후 catch 가능한 `InvalidDataException` 거부로 바뀌었다(5,005바이트는 수정 전에도 생존 — 임계는 스택 크기·빌드 구성에 따라 내려감). 회귀 테스트 10개(케이스, `NestingDepthTests` + 픽스처 `ChainMessage`·`WideChainMessage`). 테스트 114→124(net8.0·net9.0), Sandbox 전체 통과, Release 빌드 경고 0·오류 0. `Known-Issues` KI-14 해결 섹션 승격(잠재 결함 표에서 이동), `Feature-Spec` F3 깊이 가드·F7 비용, `Public-API` 중첩 깊이 계약 명문화.
- KI-6 해결 — `MessageBufferReader.ReadString` 음수 길이 접두사 검증: `-1` 만 null 로 복호하고 나머지 음수(`-2`…`int.MinValue`)는 `InvalidDataException` 거부(KI-15·KI-20 와이어 무결성 엄격 기조 동일, 경계 `EndOfStreamException` 과 구분). 회귀 테스트 4개(`WireAndBufferTests`). 테스트 93→97. `Known-Issues` KI-6 해결 섹션 승격(잠재 결함 표에서 이동), `Feature-Spec` F3 문자열 길이 접두 규약 명문화.
- KI-21 해결 — `MessageBufferReader.Skip`·`MessageBufferWriter.Advance` 음수 `count` 거부(`ArgumentOutOfRangeException`, 공개 경계에서 검증) — forward-only 규약 강제. 되돌림으로 소비한 바이트 재읽기·기록한 페이로드 덮어쓰기가 불가능해졌고, 경계 위반(`EndOfStreamException`)과 호출자 프로그래밍 오류가 분리됐다. 회귀 테스트 7개(케이스). 테스트 97→104. `Known-Issues` KI-21 해결 섹션 승격, `Public-API` 버퍼 I/O 계약 명문화.
- KI-22 해결 — `MessageBufferWriter.WriteString` 용량 산술 오버플로 제거: `4 + GetMaxByteCount(int)`(약 7.15억 자에서 음수 오버플로 → `EnsureCapacity` 증설 누락 → `GetBytes` 내부 실패) 대신 long 산술 내부 헬퍼 `GetStringBufferRequirement` 사용, 버퍼(배열) 상한 `0X7FEFFFFF` 초과 문자열은 명확한 `ArgumentException` 으로 거부. 임계값 미만 동작 불변(회귀 테스트로 고정). 회귀 테스트 9개(케이스). 테스트 104→113. `Core` 에 `InternalsVisibleTo(MessageProtocol.Tests)` 추가, `Known-Issues` KI-22 해결 섹션 승격, `Public-API` 버퍼 상한 계약 명문화.
- KI-12 해결 — 분석기 릴리스 추적 도입: `Source/MessageProtocol.CodeGenerator/AnalyzerReleases.Shipped.md`(릴리스 2.0 = `v2.0.0` 태그 기준 MSGPROT001~008, 007 만 Warning) · `AnalyzerReleases.Unshipped.md`(태그 이후 추가된 MSGPROT010·011) 추가 — SDK 자동 `AdditionalFiles` 포함에 맡기고 csproj 중복 선언은 제거. `dotnet build MessageProtocol.sln -t:Rebuild` 클린 리빌드 경고 16개(RS2008)→0개, 오류 0개. 테스트 113개(net8.0·net9.0)·Sandbox 전체 통과로 동작 불변 확인. `Known-Issues` KI-12 해결 섹션 승격(구분 행 공백 시 RS2007·중복 `AdditionalFiles` 함정 기록), `Packages` 진단 규칙 추가 시 추적 파일 갱신 규약 명문화.
- KI-23 해결 — 공개 인덱서가 직렬화 멤버로 선택돼 `message.this[]` 형태 문법 오류 코드가 무진단 생성되던 결함: `TypeMetadata` 멤버 선택에 `IPropertySymbol.IsIndexer` 제외 추가(그래프 수집측 `GetAllMembers` 도 같은 `Members` 를 써서 일괄 차단). 회귀 테스트는 수정 전 실패(생성 코드에 `this[` 존재)를 확인 후 통과. 테스트 113→114. `Known-Issues` KI-23 해결 섹션 추가, `Feature-Spec` F3 멤버 선택 규칙 명문화.
- 백로그 소진 후 신규 감사 패스 수행(생성기·Core 런타임·문서 드리프트 3개 영역 병렬) — HIGH 6건·MEDIUM 11건·LOW 9건 신규 발견. KI-3·KI-4·KI-11(2형태)·KI-14 는 현재 코드에서 잔존 재확인, 그 외 신규 결함(추상 그룹 루트 멤버 CS0117·백레퍼런스 InvalidCastException·ClassId 상한 미검증·등록 경쟁·Public-API 제네릭 표면 누락·죽은 공개 API 등)은 감사 루프 원장에 미해결로 등록.

## 2026-09-04

- KI-16 해결 — 동일 제네릭 페이로드의 두 구성이 한 그래프에 공존할 때 헬퍼 메서드 이름 충돌(소비자 CS0111 컴파일 실패). `SerializationGraph` 헬퍼 접미사에 타입 인자·중첩 타입 체인 반영 + 그래프 단위 유일성 구분자. 회귀 픽스처·왕복 테스트로 수정 전 재현 검증. 테스트 83→84. `Known-Issues` KI-17~KI-22 추가(감사 발견 미해결: `CollectionsMarshal` 미지원 벌크 가드 누락·생성 불가 페이로드 무진단·캐리어 접미사 충돌·UTF8 관대 폴백·음수 Skip/Advance·WriteString 오버플로).
- KI-17 해결 — `CollectionsMarshal` 미지원 타깃의 `List<T>` 벌크 판독 분기 할당 전 가드 격상(`개수 ≤ Remaining` → `개수×요소크기 ≤ Remaining`, long 산술, `EmitListRead`). `InternalsVisibleTo` 추가 후 `TryEmit(hasCollectionsMarshal: false)` 직접 구동 회귀 테스트(약한 가드로 역전 시 실패 검증). 테스트 84→85. `Known-Issues` KI-17 해결 승격.
- KI-18 해결 — 생성 불가 페이로드 진단 승격: 루트 메시지 추상·매개변수 없는 생성자 없음 → `MSGPROT010`, 중첩 페이로드 기본 생성 불가(추상·포지셔널 레코드) → 그래프 제외 후 멤버 단위 `MSGPROT006`, 대입 불가 멤버(get-only·init-only·읽기전용 필드) → `MSGPROT011` (`SerializationGraph.IsSerializableObjectType`·`MessageCodeGenerator.IsConstructibleMessageType`·`Member.IsDeserializableMember`, `EmitState` 사유 열거 확장). 회귀 테스트 5개. 테스트 85→90. `Feature-Spec` F5 진단 목록 갱신.
- KI-19 해결 — 제네릭 구성 등록 캐리어 접미사 충돌: `MakeCarrierSuffix` 제거 후 KI-16과 동일 전략의 공용 `SymbolNaming.MakeUniqueSuffix`(네임스페이스·중첩 체인·제네릭 인자 + 사용 접미사 집합 구분자)로 교체 — 그래프 헬퍼·캐리어 이름 체계 단일화. 동명 중첩 캐리어 회귀 테스트(수정 전 충돌 검증). 테스트 90→91.
- KI-20 해결 — 문자열 엄격 UTF-8 정책 확정: `WriteString`·`ReadString` 이 엄격 폴백(`EncoderFallback.ExceptionFallback`·`DecoderFallback.ExceptionFallback`) 사용 — 고립 서로게이트 쓰기 인코딩 예외 거부, 무효 UTF-8 읽기 `InvalidDataException` 거부(KI-15 와이어 무결성 기조 동일). 회귀 테스트 2개. 테스트 91→93. `Feature-Spec` F3 엄격 UTF-8 규칙 명문화.

## 2026-09-01

- KI-15 해결 — `MessageBufferReader.ReadDecimal` flags 검증(스케일 >28·예약 비트 → `InvalidDataException`), 무효 스케일 `decimal`이 덧셈·뺄셈에서 일으키던 원격 프로세스 크래시 경로 차단. 회귀 테스트 3개(`BufferIOTests`). 테스트 80→83. `Known-Issues` KI-15 해결 섹션 승격, `Feature-Spec` F3 decimal 검증 명문화.
- `Known-Issues` KI-14·KI-15 추가 — 온라인 게임 공격 표면 검토: 중첩 객체 재귀 판독 깊이 미제한(스택 오버플로 가능성), `ReadDecimal` 무검증 비트 재해석. 엔진 단 권고(프레임 크기 상한·레이트 제한·핸들러 인가)는 패키지 범위 밖.
- KI-15 심각도 격상(실험 검증) — 공격자 제어 `decimal` 플래그(스케일 ≥78)가 덧셈·뺄셈에서 `DecCalc` 스택 버퍼 오버플로 유발, **SIGSEGV 프로세스 종료(try/catch 불가)**. 스케일 ≤77은 안전, 곱·비교는 생존. 원격 킬 스위치 수준의 DoS.
- KI-13 해결 — 컬렉션 길이·개수 접두사 할당 전 남은 버퍼 가드: `MessageSerializeCodeEmitter.Member`의 `EmitArrayRead`·`EmitListRead` 5 변형 전부(고정 크기 `길이×요소크기 ≤ Remaining` 정확 검증, 가변 크기 `개수 ≤ Remaining` 상한, 초과 시 `EndOfStreamException`, 정책 옵션 없음). 회귀 테스트 4개 신규(악성 길이 3 + 정상 왕복 1). 테스트 76→80. `Feature-Spec` F3 컬렉션 가드 명문화, `Known-Issues` KI-13 해결 처리.
- `Known-Issues` KI-13 추가 — 프로덕션 적합성 검토: 생성 역직렬화의 길이 접두사가 남은 바이트 검증 전 컬렉션 할당 → 불신 피어 OOM DoS 가능성, 채용 전 상한 가드 권고.

## 2026-08-31

- 제네릭 구성 선언 속성 통합 ([ADR-0005](../05-Decisions/ADR-0005-Generic-Attribute-Unification.md), ADR-0004 선언 모델 대체): `[GenericMessage(typeof(닫힌 구성), ClassId)]` 단일 속성(선언부·캐리어 무관), `GenericConstructionAttribute` 제거, 제네릭+스탠드얼론=항상 제네릭 와이어(구성 선언 필수, 미선언 직렬화 예외+안내), 동일 컴파일 내 구성 중복 선언 컴파일 진단 승격, 미바운드 제네릭 거부, `MSGPROT009` 삭제. 테스트 74→76, 픽스처·Sandbox 통합 문법 이전. `Feature-Spec` F2·F5, `GLOSSARY` 동기화.
- 제네릭 구성 분산 선언 추가 (ADR-0004 보완): `[GenericConstruction(typeof(구성), ClassId)]` 캐리어 속성 — 선언부 수정 없이 타 파일/프로젝트에서 구성 추가, 생성기가 등록 클래스 출력. ClassId 보관을 내부 필드에서 런타임 레지스트리(`GetGenericClassId<T>`)로 이전(타 어셈블리 캐리어 지원), 테스트 프로젝트에 `EmitCompilerGeneratedFiles` 활성화(생성 코드 감사). 테스트 70→74, Sandbox S12 추가. `Feature-Spec` F2·F5, `GLOSSARY` 동기화.
- 제네릭 와이어 재설계 ([ADR-0004](../05-Decisions/ADR-0004-Generic-Message-Wire-Format.md), ADR-0003 대체): `[GenericMessage(typeof(...), ClassId)]` 구성 선언 속성, 헤더 플래그 Generic(0) + MessageId 뒤 구성 클래스 ID 24비트 와이어(`GenericIdHeaderSize = 7`), (MessageId, ClassId) 디스패치·모듈 로드 자동 등록(송수신 무설정), 구성 공존·다중 타입 매개변수, `MSGPROT008`·`MSGPROT009` 진단. 테스트 63→70, Sandbox S11 추가. `Feature-Spec` F1·F2·F5·범위 밖, `GLOSSARY`, `Known-Issues` 동기화.
- 제네릭 직렬화 수신 측 제약 명문화: 지연 등록은 `Serialize(object)` 경로 한정 — 역직렬화만 하는 수신 프로세스는 닫힌 구성 명시적 등록 필요 (`ADR-0003`·`Feature-Spec` 갱신).
- 제네릭 메시지 직렬화 구현 ([ADR-0003](../05-Decisions/ADR-0003-Generic-Message-Serialization.md), Known-Issues KI-1 해결): 타입 매개변수 유지 생성(partial arity·헬퍼 이름 백틱 변환), `T` 멤버 런타임 메시지 디스패치, 제네릭 타입 자동 등록 미생성(닫힌 구성 지연/수동 등록). 회귀 테스트 5개 추가(테스트 58→63), Sandbox S10 시나리오(제네릭 round-trip·T 컬렉션·object dispatch) 추가. `ADR-0002` superseded 처리, `Feature-Spec` F5·범위 밖 동기화.
- `MSGPROT007` 메시지 속성 중복 경고 진단 추가 (`Source/MessageProtocol.CodeGenerator`) — 한 타입에 메시지 속성 2개 이상이면 경고·생성 건너뜀, 회귀 테스트 2개 (테스트 56→58). `Feature-Spec` F5 진단 목록 갱신.
- `05-Decisions/ADR-0002-Generic-Message-Serialization.md` 신규 — 제네릭 메시지 직렬화 추후 지원 연기 결정. `Feature-Spec` 범위 밖·`Known-Issues` KI-1 유예·KI-2 해결 동기화.
- `06-Troubleshooting/Known-Issues.md` 신규 — 코드 리뷰 발견 문제점: 확인 버그 2건(제네릭 메시지 무진단 깨진 생성, 속성 충돌 무진단·런타임 실패) + 잠재 결함 10건.

- `README.md` v2 동기화: 런타임 타깃에 net6.0 명시, 생성기 netstandard2.0 표기, 속성 네임스페이스 안내, 저장소 구조 표 추가.
- 리뷰 라운드 2 수정: 생성기 힌트 이름 중첩 구분자를 `+`로 변경(네임스페이스 점과 충돌 제거 + 회귀 테스트), `generated-out` 컴파일 제외 가드를 `DefaultItemExcludes`로 교체(`Compile Remove`는 기본 글롭 이전 평가라 무효).
- 리뷰 라운드 1 수정: 생성기 힌트 이름 충돌 수정(네임스페이스 포함 유일 힌트 + 회귀 테스트), 벤치마크 InProcess 도구 체인 전환(실행 가능), `MessageWireFormat` 상수 2개 복원(`NullSizedPayloadLength`·`DefaultStreamCapacity`), `generated-out` 정리·컴파일 제외 가드, vault 문서 동기화(`00-AI/CONTEXT·GLOSSARY·CONVENTIONS`, `01-Overview/Home`, `02-Architecture/Overview`, `03-Reference/Public-API·Packages`).
- 재작성 구현 완료: `Source/` (Core·CodeGenerator·메타), `Test/` (Tests 54·Benchmarks), `Sandbox/` 인수 조건(전체 통과), 패키지 3종 2.0.0 pack 검증.
- `02-Architecture/Feature-Spec.md` status → approved, "Legacy 대비 재작성 변경점" 추가.
- `05-Decisions/ADR-0001-Rewrite-Bootstrap.md` 신규 — 네임스페이스 유지·테스트 신규 작성·예시 우선·패키지 2.0.0 결정.
- `02-Architecture/Feature-Spec.md` 신규 — 재작성 프로젝트 지원 기능 스펙 (Legacy 기능 패리티 기준).
