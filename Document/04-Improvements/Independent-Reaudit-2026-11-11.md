---
status: active
updated: 2026-11-11
tags: [review, reaudit, hardening]
---

# Independent Re-audit (2026-11-11)

기준 커밋 `a9f343d`(3.2.1) → 재감사 시작 리비전 `ecf9549`. 목적: 이전 하드닝 패스의 CLEAN 판정을 **신뢰하지 않고** Source/·Test/·Document/를 처음부터 다시 읽어 상용 Unity 게임 서버 사용에 남은 결함을 찾아 없애는 것. 와이어 포맷·비호환 공개 API·의존성·버전(3.2.1)·`Legacy/` 는 이번에도 불변 유지했다.

감사 방식: 변경되지 않은 기존 코드(생성기의 메타데이터·방출 경로, 런타임 진입점, 테스트 공백)에 집중했다. 이미 세 라운드 리뷰를 통과한 diff 를 반복 확인하는 대신, 한 번도 깊게 보지 않은 표면을 봤다.

## 1. 영역 × 차원 판정

| 영역 | 구조 | 보안 | 속도 | 근거 |
| --- | --- | --- | --- | --- |
| Core 런타임 | CLEAN | CLEAN | CLEAN | `artifacts/review/independent-reaudit.md` |
| MessageProtocol(패키징) | CLEAN | CLEAN | CLEAN | `artifacts/review/independent-reaudit.md` |
| CodeGenerator | CLEAN | CLEAN | CLEAN | `artifacts/review/independent-reaudit.md` |
| 방출 생성 코드 | CLEAN | CLEAN | CLEAN | `artifacts/review/independent-reaudit.md` |

검토 리비전: `1c8f489`(누적 `a9f343d..1c8f489` reviewer 최종 `VERDICT: CLEAN` / `REVIEW: APPROVE / MAJORS: 0`, 원문 `artifacts/review/final-cumulative-1c8f489.md`). 게이트 영수증: `artifacts/gates/run-1c8f489.log`(clean+build 단발, 재시도 0; test 379/379 ×2 TFM).

## 2. 발견 목록

| # | 지적 | 판정 | 근거 | 조치 |
| --- | --- | --- | --- | --- |
| 1 | 생성 래퍼가 컨테이닝 타입의 `static`/`readonly`/`ref` 수식어를 재방출하지 않아 소비자 빌드가 깨진다 (`ContainingTypeMetadata.cs:44-48`, `Define.cs:25`) | **거짓 양성** | C# 은 partial 선언 간 `static`·`readonly`·`ref` 생략을 허용한다. 실측: 지적문이 든 수식어를 모두 포함한 4형태(`static partial class`·`partial record struct`·`readonly partial struct`·`ref partial struct`)에서 `compileErrors` 0 | 컴파일로 반증. 이 형태가 계속 동작하도록 `[Theory] message_inside_an_unusual_host_shape_still_compiles` 4케이스로 고정(`GeneratorDiagnosticTests.cs`) |
| 2 | 생성 `Deserialize(byte[])` 가 빈 입력을 `EndOfStreamException` 으로, 라이브러리 진입점은 `ArgumentException` 으로 분류 (`Method.cs:184-189`) | **실결함 — 수정** | 동일 입력·동일 의미의 두 공개 경로가 다른 예외 타입 → 서버 예외 분류기가 "호출자 버그"와 "피어 프레임 손상"을 뒤바꾼다 | 생성 코드에 `data.Length == 0` 검사 추가. 회귀 3개(`EntryContractTests`), 이빨 확인(가드 제거 시 `Expected ArgumentException / Actual EndOfStreamException`). KI-56 |
| 3 | `SanitizeHintName` 이 단사가 아니다 — `My_Msg` 와 `My＿Msg`(U+FF3F) 가 같은 힌트로 접혀 `AddSource` 중복 예외 → 그 컴파일의 생성 소스 전체 유실(AD0001) (`MessageCodeGenerator.cs:438-452`) | **실결함 — 잔존** | 치환 방식이라 화이트리스트 밖 문자를 모두 `_` 로 접는다. 전 메시지가 한 콜백에서 방출되므로 파급이 전량 | 이번에 고치지 않음(아래 §4) |
| 4 | 컬렉션 판정이 `ToDisplayString()` 접두 비교와 `OriginalDefinition` 비교로 이중화 (`SerializationGraph.cs:90-92` ↔ `Member.cs:576`) | **잔존(강건성)** | 접두 일치는 "동등"보다 넓어, 표시 문자열만 같은 다른 타입에서 읽기 경로가 `List<T>` 를 대입하는 코드를 방출할 수 있다(현실 발생 낮음) | 이번에 고치지 않음(아래 §4) |
| 5 | `PooledBuffer` XML 주석이 "동시 Dispose 정확히 1회"를 계약으로 광고하지만 동시 **읽기** 규약은 없다 (`PooledBuffer.cs:14-20`) | **문서 갭** | `Span` 이 `Buffer`·`Length` 를 따로 읽어 반납과 겹치면 다른 대여자의 바이트를 가리킬 수 있다 | 이번에 고치지 않음(아래 §4) |
| 6 | 중첩 메시지 테스트가 plain 호스트만 검증 | **수정** | 1번의 반증과 함께 해소 | `[Theory]` 4케이스 추가 |

## 3. 이번에 고친 것

- **KI-56** 생성 `Deserialize(byte[])` 의 빈 입력 분류를 `ArgumentException` 으로 통일 — 와이어·정상 프레임 결과 불변, 테스트 370→379(호스트 theory 4 + 진입 계약 3 + 빌드 계약 2).
- **KI-55** 병렬 빌드에서 생성기 DLL 이 소비 프로젝트의 `Csc` 보다 늦게 만들어지던 경쟁을 `Source/Directory.Build.targets` 의 직렬 선행 빌드로 게이트 경로에서 **해결**(재시도 0). `dotnet build -t:Rebuild` 는 게이트가 아니다 — 16:15 측정 3회 중 1회 `CS0006` 실패, 18:09(`d23ce92`) 재측정 4회 전부 오류 0(`artifacts/gates/rebuild-runs.log`).
- 게이트 영수증을 손으로 쓰지 않고 스크립트 산출물로 바꿈 — 재시도 사실까지 기록한다.

## 4. 고치지 않은 항목과 이유

| 항목 | 이유 | 후속 |
| --- | --- | --- |
| 3번 힌트 이름 단사성 | 힌트 이름 체계를 이스케이프 방식으로 바꾸면 생성 파일 이름이 전부 바뀌고, 캐리어 힌트(`__GenericConstructionRegistration_…`)와의 유일성 집합을 새로 설계해야 한다. 화이트리스트가 `char.IsLetterOrDigit` 이므로 전각 밑줄(U+FF3F)뿐 아니라 결합 문자(Mn)·형식 문자(Cf: ZWJ/ZWNJ)·연결 구두점(Pc)을 포함한 **비 NFC 식별자**가 접미 `_` 형제와 충돌한다. 발동 조건이 희귀하고, 부분 수정은 오히려 다른 충돌을 만든다 | 화이트리스트 밖 문자를 `_uXXXX_` 형태의 hex 이스케이프로 바꿔 ASCII 로 단사화하고, 메시지 힌트와 캐리어 힌트(`__GenericConstructionRegistration_…`)를 하나의 사용 집합에서 검사. 회귀: `My_Msg` vs `My＿Msg` 에서 AD0001 부재 단언 |
| 4번 컬렉션 판정 이중화 | `AttributeReferences` 에 `List<>`/`IList<>` 심볼을 추가해 두 판정을 심볼 동일성으로 통일하는 변경은 생성기 전반의 타입 판정에 닿는다. 재감사에서 실제 오작동 사례를 만들지 못했으므로 근거 없이 건드리지 않는다 | 두 판정을 `SymbolEqualityComparer` 기반 단일 헬퍼로 통합 |
| 5번 동시 읽기/Dispose 규약 | 문서 계약 문제이지 구현 결함이 아니다(동기화된 Dispose 계약은 성립). 문구를 고치려면 소유권 규약을 먼저 정해야 한다 | `PooledBuffer` 주석에 "Dispose 와 동시 읽기 금지(배타적 소유)" 명문화 |

## 5. 미검증 항목 (이번에도 실측하지 않음)

| 항목 | 영향 | 현재 완화책 | 필요한 검증 |
| --- | --- | --- | --- |
| 실제 Unity 에디터의 생성기 로드 | 실패하면 생성 코드가 없어 컴파일 불가 | 생성기가 `Microsoft.CodeAnalysis.CSharp 4.3.0` 기준으로 빌드·테스트된다 | Unity 6 프로젝트에서 생성기 로드·생성 성공 로그 확인 |
| IL2CPP·Mono 의 모듈 이니셜라이저 | 실행되지 않으면 수신 디스패치가 미등록 | `MessageSerializer.RegisterAssembly(Assembly)` 와 회복 안내 예외 | IL2CPP 빌드에서 `RegisterAssembly` 후 수신 실측 |
| Managed Stripping(High) | 제네릭 구성의 리플렉션 경로가 잘리면 등록 실패 | 스트리핑 강도가 낮은 설정에서는 무영향 | High 스트리핑 빌드에서 제네릭 왕복 |
| Core netstandard2.1 바이너리 실행 | 테스트는 Core net6.0 자산을 로드 | 폴백 생성 코드는 `NetStandardFallbackTests` 로 실행 검증 | netstandard2.1 단독 소비자(Unity) 왕복 |
| ARM64 메모리 모델 | 약한 순서에서 풀 회수·게시가 이론적으로 경쟁 | `Interlocked`/`Volatile` 게시 + x64 스트레스 통과 | ARM64 실기 회귀 |
| net6.0/net7.0 소비자 빌드 | `SetCount` 부재 프로필은 텍스트로만 고정 | `TryEmit(hasSetCount:false)` 프로필로 생성·컴파일 | 해당 TFM 프로젝트 빌드 |
| `decimal` 내부 레이아웃(IL2CPP/Mono) | `WriteDecimal`/`ReadDecimal` 이 내부 비트 배치에 의존 | x64 실측 정합 | IL2CPP 빌드 왕복 |

## 6. 잔존 유지 (이전에 확정된 항목 — 새 발견으로 보고하지 않음)

KI-29(구체 베이스 멤버의 파생 필드 유실) · KI-34(공유 인스턴스의 조용한 타입 좁힘) · ADR-0006(와이어 스키마 진화 미지원) · KI-10(생성기 증분 CPU) · `System.Buffers`/`System.Memory` 중복 의존 · 값 검증 없는 enum · `throw` 블록 중복 · `global::` 미한정 · Automatic 종류 추론 · partial 파일 순서 경고 부재 · NonId 조상 판정 모호성 · 힌트 이름 대소문자 · 판정 3곳 복제 · `DeserializeFromReader<T>` 부재 · 잘린 헤더 `ArgumentException` 분류 · writer 복사/default · 컨텍스트 Dictionary 할당 · `GetGenericClassId` 조회 · Overview 2.0.0 표기 · 골든 와이어 동결 테스트 부재 · 폴백↔CollectionsMarshal 패리티 부재 · 퍼저 정준성 오라클 · 와이어 0바이트 구조체 컬렉션 거부 · 키워드 타입명 · 테스트 하네스 3벌 복제.

## 7. 게이트

| 게이트 | 결과 |
| --- | --- |
| `dotnet clean` + `dotnet build MessageProtocol.sln -c Release` (단발, 재시도 0) | 오류 0, 경고 8(기존 종류). `dotnet build -t:Rebuild` 는 게이트가 아니다 — 16:15 측정 3회 중 1회 `CS0006` 실패, 18:09(`d23ce92`) 재측정 4회 전부 오류 0(`artifacts/gates/rebuild-runs.log`) |
| `dotnet test MessageProtocol.sln -c Release` | net8.0 379/379, net9.0 379/379, 실패 0 |
| `dotnet run --project Sandbox/MessageProtocol.Sandbox -c Release` | 종료 코드 0 |
| 버전·의존성·Legacy | 3.2.1 유지, PackageReference 변경 0, `Legacy/` 변경 0 |

## 관련

- [Commercial-Server-Hardening-Review](./Commercial-Server-Hardening-Review.md) — 1차 하드닝 패스 기록
- [Known-Issues](../06-Troubleshooting/Known-Issues.md) — KI-55·KI-56
- [Public-API](../03-Reference/Public-API.md)
