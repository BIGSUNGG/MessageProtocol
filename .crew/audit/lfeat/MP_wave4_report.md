# MP L Wave 4 — F04 Unity 링커 산출물 · F06 압축 정책 종결

| 항목 | 값 |
| ----- | --- |
| 브랜치 | `feature/l4` (base `main` @ 96e37af, v3.6.0) |
| 결과 버전 | **3.6.1 (patch)** |
| 커밋 접두 | `feat(MP)-F04:` · `docs(MP)-F06:` |
| 머지·태그 | 없음 (요청대로) |
| 작업 시간 | 약 1시간 10분 (탐색·구현·게이트·문서) |

## 1. 결론

F04 는 **배포 산출물 F04 를 shipping artifact 로** 닫았다 — 두 패키지 모두 `unity~/link.xml` 을 싣고, 소비자 메시지 타입 매니페스트를 생성·검증하는 정적 도구와 스크립트가 생겼다. 공개 API·와이어·생성 코드 바이트는 불변이라 **3.6.1 patch** 다. F06 은 **코드 0줄** — DS_Communication 파이프라인 압축(3.1.0 `CompressionEnabled`)과 중복이므로 Feature-Spec F20 에 결정과 링크를 고정하고 종결했다.

## 2. F04 — Unity(IL2CPP/AOT) 링커 산출물

### 문제

생성 코드는 모듈 초기화자의 정적 메서드 참조로 등록되지만, `MessageSerializer.RegisterType`·`ProtocolScope.RegisterType`·`SerializerCache` 의 `CreateDelegate`·`RegisterAssembly` 는 **리플렉션**이다. 관리 스트리핑(Medium/High)·IL2CPP 에서 이 멤버가 잘리면 컴파일은 통과하고 첫 패킷에서 실패한다. 저장소에는 link.xml·`[Preserve]`·Unity 참조가 전무했다(`Source/`·`Test/`·`Sandbox/` grep 0).

### 산출물

| 파일 | 역할 |
| ----- | ---- |
| `Source/MessageProtocol/link.xml` | 정본. `<assembly fullname="MessageProtocol.Core" preserve="all" />` — 리플렉션 폴백은 필요한 멤버를 정적으로 알 수 없어 어셈블리 전체 보존이 유일한 안전 최소. `preserve` **명시**(생략=전체 보존이라는 암묵 규칙 비의존) |
| `Source/MessageProtocol/MessageProtocol.csproj` | `None Update="link.xml" Pack="true" PackagePath="unity~\"` |
| `Source/MessageProtocol.Core/MessageProtocol.Core.csproj` | 같은 파일을 `Link` 로 참조해 `unity~` 에 pack — 정본 1개, 패키지 2개 |
| `Test/MessageProtocol.UnityLink/` | net8.0 exe 정적 도구(공개 API 아님, 솔루션 미포함 — ContractSnapshot 과 같은 경계). `UnityLinkManifest`(순수 로직) + `Program`(CLI) |
| `Test/MessageProtocol.Tests/UnityLinkManifestTests.cs` | 11건 |
| `scripts/check-unity-linkxml`(+`.cmd`) | 배포 스키마 → 매니페스트 생성 → 전수 포함 검사 |
| `Document/Guides/Unity-Integration.md` | 설치 3경로, UPM 호환 배치, link.xml 2개 운용, 증상 진단, 보증/비보증 |
| `Document/05-Decisions/ADR-0015-unity-link-xml-artifact.md` | 결정·대안·한계 |

### CLI

```text
MessageProtocol.UnityLink --assembly <dll> [--assembly <dll> ...] --out <link.xml>
MessageProtocol.UnityLink --assembly <dll> [...] --check <link.xml>
MessageProtocol.UnityLink --validate <link.xml>
```

- 이름 규약은 **IL**: 중첩 `+` → `/`, 제네릭 **정의**는 `` `1 `` 유지. 닫힌 구성(`Envelope<Ping>`)은 넣지 않는다 — 모듈 초기화자의 `RegisterGenericConstruction<Envelope<Ping>>()` 정적 호출로 이미 보존된다.
- **자동 주입 없음**: MSBuild 타깃으로 소비자 빌드에 끼워 넣지 않았다(Unity 는 MSBuild 를 돌리지 않고, .NET 빌드에 파일 쓰기 부작용을 만들지 않는다). 명시적 1회 명령.

### 검증

| 게이트 | 명령 | 결과 |
| ----- | ---- | ---- |
| 빌드(프로젝트별 Rebuild 9개) | CodeGenerator → Core → MessageProtocol → NetStandardFixtures → ContractSnapshot → UnityLink → Tests → Benchmarks → Sandbox | 경고 **0** · 오류 **0** (9/9) |
| 테스트 net8.0 | `dotnet test Test/MessageProtocol.Tests/… -c Release` | **543 통과 / 0 실패 / 0 건너뜀** (532 + 11) |
| 테스트 net9.0 | 동일 | **543 통과 / 0 실패 / 0 건너뜀** |
| 정적 검증 스크립트 | `./scripts/check-unity-linkxml` | `schema OK`, `Wrote 74 message types from 2 assembl(y/ies)`, `covers all 74 message types` |
| 패키지 실재 | `dotnet pack` 후 `unzip -l` | `unity~/link.xml` (596 B) — `MessageProtocol.3.6.1`·`MessageProtocol.Core.3.6.1` **양쪽** |
| git status | commit 후 | clean |

매니페스트 실측: **74 타입 / 2 어셈블리** (`MessageProtocol.Tests` 69 + `MessageProtocol.NetStandardFixtures` 5).

되돌림 프로브 2종:
1. 매니페스트에서 타입 엔트리를 제거 → `dropping_a_type_entry_is_reported_as_strippable` 실패. **이 프로브가 초안의 실제 오판을 잡았다** — `preserve` 없는 `<assembly>` 를 전부 "전체 보존"으로 읽어 자식 타입만 나열한 컨테이너까지 커버로 인정했다. 수정: `preserve="all"` 이거나 **자식이 없을 때만** 전체 보존.
2. `preserve="everything"`·`<method>` 자식·fullname 누락 → 스키마 테스트 5건이 각각 거부.

### 버전 근거

**3.6.1 patch.** 공개 타입·메서드·와이어·생성 코드 바이트 불변. 패키지 **내용물**(`unity~/link.xml`)·문서·저장소 내부 도구만 추가되어 소비자 재컴파일 이유가 없다. 선례: 3.2.1(코드 주석 영어화 — non-API 소비자 접근성 patch).

## 3. F06 — 압축: 구현하지 않음 (정책 종결)

- **중복 근거** — DS_Communication 이 파이프라인 계층에서 이미 제공: `MessageQueueOptions.CompressionEnabled`(3.1.0, 기본 false), Brotli Fastest, `CompressionThresholdBytes` 512, `MaxDecompressedFrameBytes` 4MB, 와이어 길이 접두사 상위 비트 플래그, 카운터. 출처: 그쪽 README §Payload compression, `Document/03-Reference/Configuration.md`(:29, :63), `Document/02-Architecture/Pipeline.md`(:47), ADR 0016.
- **결정** — 하향 구현 원칙에 따라 MP 레벨 압축은 만들지 않는다. 헤더 여유 비트도 압축용으로 예약하지 않는다.
- **기록** — `Document/02-Architecture/Feature-Spec.md` F20 (사실 표 + 링크 + 재검토 조건: 새 소비자 요구나 DS_Communication 압축 철수 시 **새 ADR**).
- **검증** — 코드 변경 0. `Source/` 압축 심볼 grep 0 유지 확인.

## 4. 문서 동기화

| 문서 | 변경 |
| ----- | ---- |
| `README.md` | 3.6.1, Unity 설치 문단에 `unity~/link.xml` + 가이드 링크, Compatibility IL2CPP 불릿, Test 표에 UnityLink |
| `Document/03-Reference/Packages.md` | 3.6.1, pack 표 "Unity 링커 산출물" 행, IL2CPP 불릿, 가이드 링크 |
| `Document/02-Architecture/Feature-Spec.md` | **F19**(Unity 배포 산출물)·**F20**(압축 정책) 신규 |
| `Document/00-AI/CONTEXT.md` | 3.6.1, F1–F20, Test 도구, 패키지 요약(3.5.0 → 3.6.1 정정) |
| `Document/05-Decisions/ADR-0015…` | 신규 |
| `Document/Guides/Unity-Integration.md` | 신규 (`Guides/` 폴더 첫 문서) |
| `skills/messageprotocol/SKILL.md` | Unity 절에 link.xml·매니페스트 도구 불릿 3개 |
| `Document/_meta/Changelog.md` | (14) Wave 4 |

## 5. 알려진 한계

1. **실제 IL2CPP 스트리핑 빌드는 이 저장소에서 검증하지 않았다** — Unity 배치모드가 없다. 정적 검증(스키마·전수 포함)과 문서화까지만 보증하고, 실기 확인은 UniNet 샌드박스 수동 절차(가이드 6절 표)로 남긴다. 그래서 `unity~/link.xml` 은 "잘림 방지에 필요한 최소"이지 "IL2CPP 동작 증명"이 아니다.
2. **UPM 배치를 패키지로 발행하지 않는다** — `Packages/com.ds.messageprotocol/` 레이아웃은 가이드의 수동 절차다. `package.json` 자동 생성·검증은 범위 밖.
3. 도구는 저장소 내부 도구다(패키지 미포함). 소비자가 쓰려면 저장소를 받아 `dotnet run` 해야 한다 — 가이드에 명시.
4. 링커 보존은 **어셈블리 전체**다. Core 가 커지면 스트립 이득을 포기하는 트레이드오프이며, 리플렉션 폴백을 없애는 별도 작업 없이는 좁힐 수 없다(ADR-0015 대안 절에 기록).
5. 리뷰어 서브에이전트 검토는 **수행하지 않았다** — 호출 전 사용자 허가가 필요한 규칙이고, 이 작업은 Orca 디스패치로 진행되어 허가 질의 경로가 없었다. 게이트는 빌드·테스트·스크립트·패키지 실재 확인으로 대체했다.
