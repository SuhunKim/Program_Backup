# CLAUDE.md — PC_Backup2.0

이 폴더에서 작업하는 에이전트가 먼저 읽는 안내문이다.

## 먼저 읽을 것
1. `RULES.md` — 코딩·작업 규칙(최종 근거)
2. `PC_Backup2.0\ARCHITECTURE.md` — 구조와 흐름
3. `..\HANDOFF.md` — 작업 이력과 남은 일(이어받는 경우)

## 프로젝트 한 줄 요약
대상 프로그램 폴더를 ZIP 으로 백업하고(전체/선별) 원하는 시점으로 복원하며, 설정 XML 차이를 비교하는 WPF(MVVM) 데스크톱 도구. 기존 WinForms `PC_BackUp` 의 후속.

## 자주 쓰는 명령 (PowerShell)
```powershell
dotnet build D:\Server\Git_PCBackUp\PC_Backup2.0\PC_Backup2.0\PC_Backup2.0.sln
# 내부 테스트(34개) — 임시 폴더에서만 동작
D:\Server\Git_PCBackUp\PC_Backup2.0\PC_Backup2.0\_bin\SelfTest\Debug\net10.0-windows\PC_Backup2.0.SelfTest.exe
# 화면 스크린샷(창을 띄우지 않음) 후 PNG 를 열어 확인
...\PC_Backup2.0.SelfTest.exe --shots $env:TEMP\pcb2shots [시나리오 이름 일부]
```
출력이 리다이렉트되면 한글이 깨져 보일 수 있다 → `Get-Content -Encoding Default`(CP949) 로 읽거나 콘솔에서 직접 실행.

## 지켜야 할 것(요약)
- 문자열은 `string.Format` (`$"…"`·`+` 금지), 멤버 변수 `m_` 접두, 서명 주석 `// [Claude - 날짜] …`.
- 읽기 전용 속성 바인딩은 `Mode=OneWay`, Style 키와 Brush 키 이름 충돌 금지.
- 테스트·도구가 `%LOCALAPPDATA%\PC_Backup2.0` 를 건드리면 안 된다 → `AppPaths.DataRootOverride`.
- 작업 스케줄러(`schtasks`) 실제 등록은 자동 테스트로 하지 않는다.
- 화면 ViewModel 을 바꾸면 SelfTest 33·34 류 시나리오를, 서비스를 바꾸면 해당 서비스 시나리오를 함께 고친다.

## 흔한 함정
- `new App()` 을 테스트 코드에서 만들면 WPF 가 첫 이벤트 처리 때 진짜 `OnStartup`(메인 창 표시)을 실행한다 → 도구에서는 순수 `Application` 을 쓴다.
- `await` 이후가 UI 스레드로 돌아오려면 `SynchronizationContext` 가 있어야 한다(실제 앱은 자동, 도구/테스트는 직접 설정하거나 UI 객체를 건드리지 않는다).
- `ListBox.SelectedItem` 양방향 바인딩은 목록을 `Clear()` 할 때 null 을 되돌려 보낸다 → `RecoveryViewModel` 의 `m_bSyncing` 처럼 막는다.
