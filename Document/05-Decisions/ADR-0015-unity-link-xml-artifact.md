---
project: DS_MessageProtocol
type: adr
status: accepted
tags: [adr, unity, il2cpp, stripping, link.xml, packaging]
updated: 2026-11-30
---

# ADR 0015: Unity 링커 산출물(link.xml) — 정적 고정과 소비자별 생성

## Status

Accepted (2026-11-30) — 구현 MP-F04, 버전 3.6.1 (patch)

## Context

생성 코드는 `[ModuleInitializer]` 에서 `MessageSerializer.RegisterHasIdMessage<T>(T.Serialize, T.Deserialize, T.MessageId)` 처럼 **정적 메서드 참조**로 등록되므로, 링커가 그 타입을 지우지 않는 한 IL2CPP 에서도 살아남는다. 문제는 그 밖의 경로다.

- `MessageSerializer.RegisterType(Type)`·`ProtocolScope.RegisterType(Type)` 은 `type.GetMethods(...)` + `MakeGenericMethod` 로 등록 메서드를 찾고, `MessageSerializer.Cache` 는 `CreateDelegate` 로 `Serialize`/`Deserialize`/`MessageId` 를 해석한다. **리플렉션 문자열 기반 경로**라 링커가 호출 관계를 보지 못한다.
- 수신 전용 프로세스의 `MessageSerializer.RegisterAssembly(assembly)` 도 같은 리플렉션 경로를 탄다.
- Unity 의 Managed Stripping Level(Medium/High)과 IL2CPP `--strip-engine-code` 조합에서는 위 경로가 가리키는 멤버가 잘릴 수 있고, 증상은 **첫 패킷에서** `MissingMethodException`·`KeyNotFoundException`(등록 없음)·`TypeInitializationException` 이다. 컴파일은 통과하므로 개발 중에는 보이지 않는다.

그런데 NuGet 패키지는 Unity 링커 디스크립터를 자동으로 배포하지 않고, UPM 은 NuGet 을 소비하지 않는다. 이 저장소에는 Unity 배치모드·IL2CPP 가 없어 링커를 CI 에서 실제로 돌릴 수 없다.

## Decision

### 1. 패키지에 `unity~/link.xml` 을 넣고 런타임 어셈블리를 통째로 보존한다

`MessageProtocol`·`MessageProtocol.Core` nupkg 모두 `unity~/link.xml` 을 포함한다. 내용은 하나다:

```xml
<linker>
  <assembly fullname="MessageProtocol.Core" preserve="all" />
</linker>
```

리플렉션 폴백은 어느 멤버가 필요한지 정적으로 알 수 없으므로 **어셈블리 전체 보존**이 유일하게 안전한 최소 보장이다(코어 런타임은 작고, 생성 경로의 핫패스는 어차피 직접 호출이라 스트리핑 이득이 없다). `preserve="all"` 을 **명시**한다 — 속성 생략은 "전체 보존"이라는 암묵 규칙에 기대게 되고, 소비자가 파일을 편집할 때 의미가 뒤집히기 쉽다.

폴더 이름 `unity~` 는 UPM 관례(끝 `~` = Unity 애셋 파이프라인이 임포트하지 않는 폴더)를 따른다. 이 파일은 소비자가 **`Assets/<폴더>/link.xml`** 로 **복사해서 쓰는 데이터**이지 자동 임포트될 애셋이 아니다. 이름을 바꾸면 Unity 가 읽지 않으므로 복사할 때도 반드시 `link.xml` 이어야 한다. `Assets/` 아래 디렉터리가 다르면 기존 `link.xml` 과 공존하고 Unity 가 병합하므로, 패키지가 직접 애셋을 밀어 넣지 않는 편이 안전하다.

### 2. 소비자 메시지 타입은 소비자 빌드에서 생성한다 (`MessageProtocol.UnityLink`)

패키지 시점에는 소비자 타입 이름을 알 수 없으므로, 소비자가 만든 어셈블리를 리플렉션해 **타입 단위 매니페스트**를 생성하는 도구를 둔다.

- `Test/MessageProtocol.UnityLink` — net8.0 exe, 공개 API 없음(테스트가 참조).
- 입력: 빌드된 소비자 어셈블리(여러 개 허용). `IMessageSerializable<>` 구현 타입을 전수 열거한다 — 생성 코드든 손으로 쓴 메시지든 등록 경로가 같으므로 구분하지 않는다.
- 출력: `MessageProtocol.Core` 전체 보존 + 어셈블리별 `<assembly fullname="…">` 컨테이너 안에 타입마다 `preserve="all"`. 이름은 IL 규약(중첩 `+` → `/`, 제네릭 정의는 `` `1 `` 유지). `--out` 의 파일 이름이 `link.xml` 이 아니면 도구가 exit 2 로 거부한다 — Unity 가 읽지 않는 이름을 안내하지 않기 위해서다.
- 닫힌 제네릭 구성(`Envelope<Ping>`)은 넣지 않는다. 생성 모듈 초기화자가 `RegisterGenericConstruction<Envelope<Ping>>()` 를 **정적 호출**하므로 링커가 이미 그 인스턴스화를 본다.
- 컨테이너에 `preserve` 를 생략한 것은 "자식 타입만 보존"이라는 디스크립터 의미를 그대로 쓰기 위해서다. 어셈블리를 통째로 보존하면 소비자 앱 전체가 스트리핑에서 빠져 이득이 사라진다.

도구를 MSBuild 타깃으로 소비자 빌드에 **자동 주입하지 않는다**. Unity 는 MSBuild 를 돌리지 않고, .NET 소비자에게도 빌드 중 리플렉션·파일 쓰기는 놀랄 만한 부작용이다. 생성은 명시적 1회 명령으로 둔다.

### 3. 검증은 정적으로 고정하고, 실기 검증은 저장소 밖으로 명시한다

Unity 배치모드가 없으므로 CI 에서 링커를 돌릴 수 없다. 대신 다음을 고정한다.

- 스키마 검사 — `<linker>` 루트, 허용 요소(`assembly`/`type`), `<type>` 은 반드시 `<assembly fullname>` 컨테이너 안, `fullname` 존재, `preserve` 값(`all`/`fields`/`methods`/`nothing`). 루트 레벨 `<type>` 은 거부한다.
- 전수 포함 검사 — 소비자 어셈블리의 메시지 타입이 전부 루트되었는지. 타입 엔트리는 **해당 타입이 실제로 속한 어셈블리 컨테이너 안에서 `preserve="all"`** 이어야 하고, 어셈블리 전체 보존은 명시적 `preserve="all"` 또는 자식 없는 `<assembly>` 만 인정한다. `preserve="nothing"`·`fields`·`methods` 는 미루팅으로 본다. 컨테이너 이름을 바꾸거나 타입을 다른 컨테이너로 옮기면 실패한다.
- 배포 파일 검사 — nupkg 에 실리는 `Source/MessageProtocol/link.xml` 이 스키마를 지키고 Core 를 **정확한 어셈블리명으로** 명시적으로 전체 보존하는지. Core 이름이 다르거나 엔트리가 없으면 실패한다. `--package` 는 실제 nupkg 의 `unity~/link.xml` 존재·스키마·Core 루트를 검사한다.
- 의존성 누락 — 소비자 어셈블리의 참조가 빠져 `GetTypes()` 가 `ReflectionTypeLoadException` 을 던지면 비정상 종료(127)가 아니라 `cannot verify` 진단 + **exit 3** 으로 실패한다. 검증 불가를 통과로 바꾸지 않는다.
- 실행: `scripts/check-unity-linkxml` (+ `.cmd`), 테스트 `UnityLinkManifestTests.cs`·`UnityLinkManifestVerifierTests.cs`. 스크립트는 변조 5종(보존 수준·컨테이너명·루트 타입·Core 이름·타입 누락)을 `--verify-mutations` 로 전부 거부하는지 확인하고 nupkg 두 개를 검사한다.

실제 IL2CPP 스트리핑·빌드 검증은 **UniNet 샌드박스에서 수동**으로 한다(High stripping + IL2CPP 빌드 + 왕복 1회). 이 한계는 가이드·README·테스트 주석에 적는다 — "검증했다"는 문장은 저장소가 실제로 돌린 것만 가리킨다.

## Alternatives considered

- **생성기가 `[Preserve]` 를 방출** — 기각. `UnityEngine.Scripting.PreserveAttribute` 를 생성 코드가 참조하면 Unity 어셈블리가 없는 .NET 빌드가 깨지고, 생성기 출력이 런타임 대상에 의존하게 된다. `[Preserve]` 는 소비자 타입에 붙는 것이지 라이브러리가 대신 붙일 수 있는 것이 아니다.
- **nupkg 에 MSBuild `.targets` 를 넣어 소비자 프로젝트에 link.xml 자동 생성** — 기각. Unity 는 MSBuild 를 돌리지 않아 정작 필요한 곳에서 동작하지 않고, .NET 소비자 빌드에 파일 쓰기 부작용을 만든다.
- **패키지 link.xml 에 소비자 타입을 미리 나열** — 불가능. 패키지 시점에 소비자 타입을 모른다.
- **모든 메시지 타입에 `preserve="all"` 만 두고 도구 없이 문서로 안내** — 기각. 타입 목록은 메시지가 추가될 때마다 바뀌므로 손으로 유지하면 반드시 누락된다(누락 = 런타임에만 보이는 첫 패킷 실패). 전수 검사가 있는 도구가 필요하다.

## Consequences

- 소비자는 ① 패키지의 `unity~/link.xml` 을 `Assets/<폴더>/link.xml` 로 복사하고 ② 자기 메시지 매니페스트를 `Assets/<다른 폴더>/link.xml` 로 생성해 함께 두어야 한다. 둘 다 이름은 `link.xml` 이고, 디렉터리가 달라 공존하며 Unity 가 병합한다. 두 단계 모두 가이드에 있다.
- 메시지를 추가하면 매니페스트를 다시 생성해야 한다. 자동화하지 않은 대가이며, `--check` 가 누락을 즉시 알려준다.
- `MessageProtocol.Core` 는 통째로 보존되므로 소비자가 Core 내부 타입까지 스트리핑으로 줄이는 이득은 포기한다.
- 실제 IL2CPP 결과는 이 저장소의 CI 가 보증하지 않는다. 회귀는 UniNet 샌드박스 수동 절차에서만 잡힌다.
- 패키지 산출물이 늘어난다(`unity~/link.xml`, 수 KB). public API·와이어·생성 코드 바이트는 불변.

## 버전 정책

**3.6.1 (patch)** — 공개 타입·메서드·와이어·생성 코드 불변이고, 패키지 내용물(링커 디스크립터)과 문서·검증 도구만 추가된다. 소비자 코드가 다시 컴파일할 이유가 없으므로 minor 가 아니다(선례: 3.2.1 소비자 접근성 patch).

## 검증

- `Test/MessageProtocol.Tests/UnityLinkManifestTests.cs` + `UnityLinkManifestVerifierTests.cs` 24건(net8.0 실측) — 배포 link.xml 스키마·Core 전체 보존, 생성 매니페스트의 전수 포함(74타입/2어셈블리), 다중 어셈블리, 타입 엔트리 누락 탐지, 스키마 거부, IL 이름 규약(`` `1 ``·`/`), 자식 없는 `<assembly>` = 전체 보존, 보존 수준 3종 미루팅, 컨테이너명·소속 불일치, 루트 레벨 `<type>`, Core 이름 변경·누락, `Assembly-CSharp.dll` 의존성 누락 exit 3, nupkg `unity~/link.xml` 존재·이름, `--out` 파일명 거부, 변조 5종 전부 거부.
- `scripts/check-unity-linkxml` — ① 배포 파일 스키마 ② Tests + NetStandardFixtures 매니페스트 생성(`Assets/.../link.xml`) ③ `--check` 전수 포함 ④ 변조 5종 거부 ⑤ `dotnet pack` 후 양쪽 nupkg `--package`. 실측: `link.xml covers all 74 message types in 2 assembl(y/ies)`, 5/5 mutants rejected, 양쪽 `package OK`.
- 되돌림 프로브: 생성 매니페스트에서 임의 타입 엔트리를 지우면 누락 탐지가, `preserve="all"` 을 `nothing` 으로 바꾸면 보존 수준 테스트가, 컨테이너 이름을 바꾸면 소속 테스트가, Core 이름을 바꾸면 Core 동일성 테스트가 실패한다(각각 실제로 확인).
