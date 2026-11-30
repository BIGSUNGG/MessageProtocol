---
project: DS_MessageProtocol
type: guide
status: stable
tags: [unity, il2cpp, stripping, link.xml, upm, packaging]
updated: 2026-11-30
---

# Unity 연동 가이드 — 설치, UPM 배치, IL2CPP 스트리핑

> 대상: Unity 6.0 LTS(6000.0.x) 이상, IL2CPP + Managed Stripping Level Medium/High 로 빌드하는 프로젝트.
> 결론: **`link.xml` 두 개**를 `Assets/` 에 둔다 — ① 패키지가 주는 런타임 보존 ② 네 메시지 타입 보존.

## 1. 왜 필요한가

생성 코드는 모듈 초기화자에서 정적 메서드 참조로 자기를 등록하므로 링커가 그 타입을 보존한다. 하지만 다음 경로는 **리플렉션**이라 링커가 호출 관계를 보지 못한다.

- `MessageSerializer.RegisterType(Type)` / `ProtocolScope.RegisterType(Type)` — `GetMethods` + `MakeGenericMethod`
- `MessageSerializer.Cache` 의 `CreateDelegate` — `Serialize`/`Deserialize`/`MessageId` 해석
- 수신 전용 프로세스의 `MessageSerializer.RegisterAssembly(assembly)`

스트리핑이 이 멤버를 지우면 **컴파일은 통과하고 첫 패킷에서** `MissingMethodException`·`KeyNotFoundException`(등록 없음)·`TypeInitializationException` 이 난다. 자세한 결정 기록: [ADR-0015](../05-Decisions/ADR-0015-unity-link-xml-artifact.md).

## 2. 설치

Unity Package Manager 는 NuGet 을 직접 소비하지 않는다. 셋 중 하나를 쓴다.

| 방법 | 절차 | 비고 |
| ------ | ------ | ------ |
| NuGetForUnity | `MessageProtocol` 설치 | Core·CodeGenerator 가 의존성으로 따라온다 |
| 로컬 폴더 피드 | `dotnet pack -c Release -o <folder>` → 그 폴더를 NuGet 소스로 추가 | 사내 오프라인 환경 |
| DLL 직접 참조 | `lib/netstandard2.1` 의 `MessageProtocol.Core.dll` + 분석기 `MessageProtocol.CodeGenerator.dll` | 세밀 제어. `.meta` 는 Unity 가 생성 |

생성기는 Roslyn 4.3 을 참조하므로(3.2.0+) Unity 6 의 번들 컴파일러에서 CS9057 없이 로드된다.

## 3. UPM 호환 배치 (nupkg 없이)

Unity 프로젝트에 `Packages/com.ds.messageprotocol/` 폴더를 만들고 다음 모양으로 둔다. `link.xml` 은 패키지의 `unity~/link.xml` 을 그대로 가져다 쓴다.

```text
Packages/com.ds.messageprotocol/
  package.json
  Runtime/
    MessageProtocol.Core.dll
    MessageProtocol.Core.dll.meta
    MessageProtocol.CodeGenerator.dll        # analyzers/dotnet/cs, label: RoslynAnalyzer
    link.xml                                  # 패키지의 unity~/link.xml 사본
```

```json
{
  "name": "com.ds.messageprotocol",
  "version": "3.6.1",
  "displayName": "DS MessageProtocol",
  "description": "Compile-time binary message serialization (runtime + source generator).",
  "unity": "6000.0",
  "author": { "name": "BIGSUNGG" },
  "keywords": ["serialization", "networking", "messages"]
}
```

- `Packages/` 아래의 `link.xml` 은 프로젝트 전체에 적용된다 — Unity 는 프로젝트 안의 모든 `link.xml` 을 합쳐서 링커에 넘긴다.
- 분석기 DLL 의 `.meta` 에 `RoslynAnalyzer` 라벨이 없으면 Unity 가 생성기를 로드하지 않는다(생성 코드가 없어 `MessageId` 참조에서 컴파일 실패).
- 로컬 경로 의존: `Packages/manifest.json` 의 `"dependencies"` 에 `"com.ds.messageprotocol": "file:../../DS_MessageProtocol/upm"` 처럼 넣어도 같은 효과다. 배포용으로는 이 폴더를 Git URL·타르볼로 묶는다.

## 4. link.xml 두 개 두기

### ① 런타임 보존 — 패키지 제공

nupkg 의 `unity~/link.xml` 을 `Assets/MessageProtocol/link.xml` 로 복사한다. 내용은 `MessageProtocol.Core` 전체 보존 한 줄이다. 이 파일은 소비자가 고칠 필요가 없다.

### ② 메시지 타입 보존 — 소비자 빌드에서 생성

패키지는 네 타입 이름을 모른다. 빌드된 어셈블리에서 목록을 뽑는다.

```bash
# 저장소 체크아웃에서 도구를 한 번 빌드
dotnet build Test/MessageProtocol.UnityLink/MessageProtocol.UnityLink.csproj -c Release

# Unity 가 만든 소비자 어셈블리를 입력으로 (여러 개 허용)
dotnet run --project Test/MessageProtocol.UnityLink -c Release --no-build -- \
  --assembly "Library/ScriptAssemblies/Assembly-CSharp.dll" \
  --out "Assets/MessageProtocol/messages.link.xml"
```

결과는 어셈블리별 컨테이너 + 타입마다 `preserve="all"` 이다.

```xml
<linker>
  <assembly fullname="MessageProtocol.Core" preserve="all" />
  <assembly fullname="Assembly-CSharp">
    <type fullname="Game.Net.Ping" preserve="all" />
    <type fullname="Game.Net.Envelope`1" preserve="all" />
  </assembly>
</linker>
```

- 중첩 타입은 `/`, 제네릭 정의는 `` `1 `` 로 적힌다(IL 규약).
- 닫힌 구성(`Envelope<Ping>`)은 넣지 않는다 — 생성 초기화자가 `RegisterGenericConstruction<Envelope<Ping>>()` 를 정적 호출하므로 링커가 이미 본다.

손으로 관리해도 되지만, 메시지를 추가할 때마다 빠뜨리면 **런타임에만** 드러난다. 그래서 검사 모드를 쓴다.

```bash
dotnet run --project Test/MessageProtocol.UnityLink -c Release --no-build -- \
  --assembly "Library/ScriptAssemblies/Assembly-CSharp.dll" \
  --check "Assets/MessageProtocol/messages.link.xml"
# 빠진 타입이 있으면 exit 1 + "not rooted by link.xml: <어셈블리>: <타입>"
```

## 5. 확인 절차 (실기)

1. Player Settings → **Managed Stripping Level: High**, **IL2CPP**, Target Architecture 는 실제 배포와 동일하게.
2. Development Build 로 빌드해 첫 프레임 왕복(송신 1 + 수신 1)을 로그로 확인한다.
3. 증상별 원인:
   - `KeyNotFoundException` — 등록이 없다. `MessageSerializer.RegisterAssembly` 또는 link.xml ② 누락.
   - `MissingMethodException` / `MissingFieldException` — 리플렉션이 찾는 멤버가 잘렸다. ① 누락.
   - `TypeInitializationException` — 모듈 초기화자 안에서 위 둘이 터진 것. 내부 예외를 본다.
4. 스트리핑을 끈 빌드와 프레임 바이트가 같은지 비교한다(링커는 와이어에 영향을 주면 안 된다).

## 6. 이 저장소가 보증하는 것 / 보증하지 않는 것

| 항목 | 상태 |
| ------ | ------ |
| 배포 `link.xml` 스키마·Core 전체 보존 | 테스트로 고정 (`UnityLinkManifestTests`) |
| 소비자 메시지 타입 전수 포함 | 테스트 + `scripts/check-unity-linkxml` 로 고정 (실측 74타입/2어셈블리) |
| 타입 엔트리 누락 탐지 | 되돌림 프로브로 고정 |
| 실제 IL2CPP 스트리핑 결과 | **이 저장소 CI 범위 밖** — Unity 배치모드가 없다. UniNet 샌드박스에서 수동 확인 |
| UPM 배치 자동 생성 | 없음 — 위 3절은 수동 배치 절차다 |

실기 검증을 자동화하려면 Unity 가 설치된 별도 잡(배치모드 + `-executeMethod` 로 IL2CPP 빌드)이 필요하고, 이 저장소의 게이트에는 포함되지 않는다.

## 관련

- [ADR-0015](../05-Decisions/ADR-0015-unity-link-xml-artifact.md) — 결정과 대안
- [Feature-Spec F19](../02-Architecture/Feature-Spec.md) — 스펙·검증 범위
- [Packages](../03-Reference/Packages.md) — 패키지 구성·버전
- [README](../../README.md) — 설치·호환성 요약
