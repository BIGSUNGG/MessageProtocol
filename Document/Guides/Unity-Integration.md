---
project: DS_MessageProtocol
type: guide
status: stable
tags: [unity, il2cpp, stripping, link.xml, upm, packaging]
updated: 2026-11-30
---

# Unity 연동 가이드 — 설치, UPM 배치, IL2CPP 스트리핑

> 대상: Unity 6.0 LTS(6000.0.x) 이상, IL2CPP + Managed Stripping Level Medium/High 로 빌드하는 프로젝트.
> 결론: Unity 는 **`Assets/` 아래의 `link.xml`** 만 읽는다. 파일 이름은 반드시 `link.xml` 이다.
> ① 런타임 보존은 nupkg 의 `unity~/link.xml` 을 `Assets/<폴더>/link.xml` 로 복사하고,
> ② 메시지 보존은 도구가 만든 `Assets/<폴더>/link.xml` 을 둔다. 두 파일은 디렉터리가 달라 공존하며, 한 파일로 합쳐도 된다.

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

Unity 프로젝트의 `Packages/` 아래에 패키지 폴더를 만들고 다음 모양으로 둔다. **패키지 폴더 안에는 `link.xml` 을 넣지 않는다** — Unity 는 `Packages/` 아래의 링커 디스크립터를 읽지 않는다. 링커 파일은 4절처럼 소비자 `Assets/` 에 둔다.

```text
Packages/com.ds.messageprotocol/
  package.json
  Runtime/
    MessageProtocol.Core.dll
    MessageProtocol.Core.dll.meta
    MessageProtocol.CodeGenerator.dll        # analyzers/dotnet/cs, label: RoslynAnalyzer
```

```json
{
  "name": "com.ds.messageprotocol",
  "version": "3.6.3",
  "displayName": "DS MessageProtocol",
  "description": "Compile-time binary message serialization (runtime + source generator).",
  "unity": "6000.0",
  "author": { "name": "BIGSUNGG" },
  "keywords": ["serialization", "networking", "messages"]
}
```

- `Packages/` 아래에 만든 폴더는 Unity 가 임베디드 패키지로 자동 인식한다. 다른 위치에 두려면 `Packages/manifest.json` 의 `"dependencies"` 에 `"com.ds.messageprotocol": "file:<패키지 폴더 경로>"` 를 넣는다.
- 분석기 DLL 의 `.meta` 에 `RoslynAnalyzer` 라벨이 없으면 Unity 가 생성기를 로드하지 않는다(생성 코드가 없어 `MessageId` 참조에서 컴파일 실패).
- UPM 으로 배포할 때도 `link.xml` 은 패키지에 넣지 않는다. 소비자가 nupkg 의 `unity~/link.xml` 을 `Assets/` 로 복사하거나, 아래 한 줄을 `Assets/<폴더>/link.xml` 로 직접 만든다.

```xml
<linker>
  <assembly fullname="MessageProtocol.Core" preserve="all" />
</linker>
```

## 4. Unity 가 읽는 link.xml 배치

Unity 는 `Assets/` 또는 그 하위 디렉터리에서 **정확히 `link.xml`** 이라는 파일만 수집해 모두 합친 뒤 링커에 넘긴다. 따라서:

- `Assets/MessageProtocol/link.xml`, `Assets/MessageProtocol.Consumer/link.xml` — 읽힌다.
- `Packages/com.ds.messageprotocol/Runtime/link.xml` — 읽히지 않는다.
- `Assets/MessageProtocol/messages.link.xml`, `Assets/MessageProtocol.link.xml` — 이름이 달라 읽히지 않는다.

### ① 런타임 보존 — 패키지 제공 파일을 Assets 로 복사

nupkg 의 `unity~/link.xml` 을 `Assets/MessageProtocol/link.xml` 로 복사한다. 내용은 `MessageProtocol.Core` 전체 보존 한 줄이다. 이 파일은 소비자가 고칠 필요가 없다.

### ② 메시지 타입 보존 — 소비자 빌드에서 생성

패키지는 네 타입 이름을 모른다. 빌드된 어셈블리에서 목록을 뽑는다.

```bash
# 저장소 체크아웃에서 도구를 한 번 빌드
dotnet build Test/MessageProtocol.UnityLink/MessageProtocol.UnityLink.csproj -c Release

# Unity 가 만든 소비자 어셈블리를 입력으로 (여러 개 허용)
dotnet run --project Test/MessageProtocol.UnityLink -c Release --no-build -- \
  --assembly "Library/ScriptAssemblies/Assembly-CSharp.dll" \
  --out "Assets/MessageProtocol.Consumer/link.xml"
```

`--out` 의 파일 이름이 `link.xml` 이 아니면 도구가 거부한다(exit 2). 디렉터리는 `Assets/` 아래 아무 곳이나 가능하다. 결과는 어셈블리별 컨테이너 + 타입마다 `preserve="all"` 이며, `MessageProtocol.Core` 루트도 함께 들어간다.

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
- 도구 산출물은 Core 루트를 포함하므로 **②만으로도 자체 충분**하다. ①은 손으로 메시지 목록을 관리하는 프로젝트를 위한 보험이다.

손으로 관리해도 되지만, 메시지를 추가할 때마다 빠뜨리면 **런타임에만** 드러난다. 그래서 검사 모드를 쓴다.

```bash
dotnet run --project Test/MessageProtocol.UnityLink -c Release --no-build -- \
  --assembly "Library/ScriptAssemblies/Assembly-CSharp.dll" \
  --check "Assets/MessageProtocol.Consumer/link.xml"
# 빠진 타입이 있으면 exit 1 + "not rooted: <어셈블리>: <타입>"
```

`--check` 는 다음을 모두 만족해야 통과한다.

- 스키마가 유효하고, `<type>` 은 반드시 `<assembly fullname="…">` 컨테이너 안에 있다(루트 레벨 `<type>` 은 실패).
- 타입 엔트리는 `preserve="all"` 이다. `preserve="nothing"`·`fields`·`methods` 는 그 타입을 루팅하지 않는다.
- 타입 엔트리는 **그 타입이 실제로 속한 어셈블리 컨테이너** 안에 있다(컨테이너 이름을 바꾸거나 다른 컨테이너로 옮기면 실패).
- `MessageProtocol.Core` 가 정확한 이름으로 어셈블리 전체 보존되어 있다. 이름을 바꾸거나 엔트리를 지우면 실패한다.
- 소비자 어셈블리의 메시지 타입이 하나도 빠지지 않았다.

### 의존성 누락은 "검증 불가" 로 실패한다

도구는 소비자 DLL 옆에서 의존성을 찾는다. `Assembly-CSharp.dll` 은 `UnityEngine.CoreModule.dll` 등을 참조하므로, 스크래치 폴더에 `Assembly-CSharp.dll` 과 참조된 `UnityEngine.*.dll` 을 함께 복사한 뒤 그 DLL 을 `--assembly` 로 넘긴다. 의존성이 빠지면 `GetTypes()` 가 `ReflectionTypeLoadException` 을 던지는데, 도구는 이를 비정상 종료로 흘리지 않고 다음처럼 **exit 3 (검증 불가)** 으로 실패한다.

```text
cannot verify: one or more types of 'Assembly-CSharp' could not be loaded because a referenced assembly is missing
  Could not load file or assembly 'UnityEngine.CoreModule, Version=0.0.0.0, ...'
copy the consumer assembly's dependencies beside it (for Assembly-CSharp.dll: UnityEngine.*.dll) and retry.
```

### 여러 파일·여러 소비자 합치기

- `--assembly` 를 여러 번 주면 한 파일 안에 어셈블리별 `<assembly>` 컨테이너가 생긴다. 그대로 `Assets/.../link.xml` 한 파일로 쓴다.
- 팀별로 파일을 따로 두려면 각 파일을 `Assets/TeamA/link.xml`, `Assets/TeamB/link.xml` 처럼 **다른 디렉터리**에 두고 둘 다 이름을 `link.xml` 으로 맞춘다. Unity 가 전부 합친다.
- 손으로 합칠 때는 하나의 `<linker>` 안에 `<assembly>` 엔트리를 이어 붙인다. `MessageProtocol.Core` 엔트리는 한 번만 두면 된다.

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
| 배포 `link.xml` 스키마·Core 전체 보존 | 테스트로 고정 (`UnityLinkManifestTests`, `ValidateRuntimeManifest`) |
| 생성 파일명 `link.xml` 강제 | 테스트 + CLI exit 2 로 고정 |
| `preserve="all"` 만 타입 루팅으로 인정 | 변조 fixture 로 고정 |
| 어셈블리 컨테이너 소속 일치 | 변조 fixture 로 고정 |
| Core 어셈블리 이름 일치 | 테스트 + 변조 fixture 로 고정 |
| 소비자 메시지 타입 전수 포함 | 테스트 + `scripts/check-unity-linkxml` (실측 74타입/2어셈블리) |
| 의존성 누락 fail-closed | `Assembly-CSharp.dll` 통합 픽스처로 고정 (exit 3) |
| nupkg 양쪽의 `unity~/link.xml` | 스크립트가 `dotnet pack` 후 실제 nupkg 검사 |
| 실제 IL2CPP 스트리핑 결과 | **이 저장소 CI 범위 밖** — Unity 배치모드가 없다. UniNet 샌드박스에서 수동 확인 |
| UPM 배치 자동 생성 | 없음 — 위 3·4절은 수동 배치 절차다 |

실기 검증을 자동화하려면 Unity 가 설치된 별도 잡(배치모드 + `-executeMethod` 로 IL2CPP 빌드)이 필요하고, 이 저장소의 게이트에는 포함되지 않는다.

## 관련

- [ADR-0015](../05-Decisions/ADR-0015-unity-link-xml-artifact.md) — 결정과 대안
- [Feature-Spec F19](../02-Architecture/Feature-Spec.md) — 스펙·검증 범위
- [Packages](../03-Reference/Packages.md) — 패키지 구성·버전
- [README](../../README.md) — 설치·호환성 요약
