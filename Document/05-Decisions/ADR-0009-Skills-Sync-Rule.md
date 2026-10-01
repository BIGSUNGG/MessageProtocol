---
project: DS_MessageProtocol
type: adr
status: accepted
tags: [adr, harness, skills, agents]
updated: 2026-09-30
---

# ADR 0009: 공개 API 변경 시 Skills 반영 규칙 — AGENTS.md 규칙 추가

## Status

Accepted (2026-09-30)

## Context

2026-09-30 라이브러리 소비자 에이전트용 사용자 매뉴얼 스킬 `skills/messageprotocol/SKILL.md` 를 신설했다(같은 날 Changelog 참조). 그런데 하네스의 기존 동기화 규칙은 `Document/` vault(doc-sync 절차 + doc-guard 훅)와 `README.md` 만 커버하고, 스킬 파일은 어디에도 갱신 의무가 없다. 공개 API가 바뀌어도 스킬이 조용히 낡는 문서가 거짓말하는 또 다른 경로가 된다.

## Decision

1. **AGENTS.md 핵심 원칙 1(문서 우선)에 "Skills 갱신" 규칙을 추가한다.** 공개 API(공개 타입·메서드·MSGPROT 진단·예외 동작)를 추가·수정·제거했을 때는 같은 세션에서 `skills/messageprotocol/SKILL.md` 에도 반영한다.
2. **트리거는 README 갱신 규칙과 동일한 "공개 API 변경"으로 통일한다.** internal 전용 리팩토링은 트리거가 아니다 — 스킬이 다루는 것은 공개 표면이므로 오탐이 없다.
3. **메커니즘은 AGENTS.md 한 곳만 둔다.** AGENTS.md 는 pi 가 모든 세션에 자동 로드하는 유일한 상시 규칙 파일이므로 규칙의 실효 집행점은 여기 하나면 충분하다(YAGNI).

### 기각된 대안

- **절차+훅 방식**(doc-sync 스킬 표에 `skills/` 갱신 행 추가 + doc-guard.ts 가 Source/ 변경 시 skills/ 미갱신도 경고): 기존 Document/ 보호막(절차+훅)과 parity 는 있지만, 스킬은 1개 파일이고 규칙 한 줄로 충분하다. 훅 코드와 그 유지보수 비용 대비 효과가 낮아 기각했다. 스킬이 늘어나거나 규칙 준수가 실제로 빠지는 것이 관찰되면 그때 훅 확장을 재검토한다.
- **doc-sync 스킬·HARNESS.md 도 함께 갱신**: 사용자 결정(2026-09-30)으로 의도적으로 제외했다. 이는 HARNESS.md 자체 규칙("하네스를 변경하면 이 문서와 Changelog 를 갱신한다")과의 편차이며, 본 ADR 이 그 사실을 기록한다. HARNESS.md 의 구성 요소 표는 다음 하네스 변경 시 함께 정리한다.

## Consequences

- 공개 API 변경 작업의 완료 조건에 스킬 갱신이 포함된다. 검증 수단은 AGENTS.md 규칙(상시 로드)뿐이고 자동 감시(doc-guard 확장)는 없다 — 규칙 미준수가 리뷰·감시 없이 통과될 수 있다는 한계를 수용한다.
- 본 변경 자체는 reviewer 검토를 생략했다(사용자 결정) — AGENTS.md 규칙 1줄과 ADR·Changelog 문서 변경뿐이기 때문이다.
