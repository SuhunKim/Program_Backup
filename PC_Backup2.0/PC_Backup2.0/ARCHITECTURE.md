# PC_Backup2.0 구조 설명 (ARCHITECTURE)

기존 WinForms `PC_BackUp` 의 기능을 WPF(MVVM)로 다시 만든 프로그램이다. 이 문서는 "어디에 무엇이 있고 서로 어떻게 연결되는가"만 적는다.
코딩 규칙은 `..\RULES.md`, 검증 결과는 `..\docs\review\` 를 본다.

## 1. 한눈에 보기

```
UI (WPF View .xaml)  ──바인딩──▶  ViewModel (Kernel\GUI\…)  ──호출──▶  Services\…  ──▶  파일 시스템(ZIP·manifest·원본 폴더)
        ▲                              │                                    │
        └────── IUiServices (대화상자·토스트·파일 선택·화면 이동) ◀───────────┘  ServiceHub(공유 서비스·현재 설정·이벤트)
```

- **View 는 로직이 없다.** 버튼은 ViewModel 의 `ICommand`, 값은 바인딩. 코드비하인드는 드래그&드롭 같은 순수 UI 이벤트(`Ui<동작>_<설명>`)만 가진다.
- **ViewModel 은 창을 모른다.** 대화상자·토스트·화면 이동·파일 선택은 `IUiServices` 로만 요청한다 → 창 없이 테스트 가능(SelfTest 의 `FakeUi`).
- **Services 는 WPF 를 모른다.** 진행률은 `IProgress<OperationProgress>`, 취소는 `CancellationToken`, 결과는 `OperationResult`.
- 외부 NuGet 패키지는 쓰지 않는다(MVVM 기반 클래스, 달력, 차이 비교 모두 직접 구현).

## 2. 폴더 구조

```
PC_Backup2.0\
├─ App.xaml / App.xaml.cs            시작: 명령줄(CLI) 분기 → 중단된 복원 복구 → 테마 적용 → 메인 창
├─ MainWindow.xaml(.cs)              사이드바 + 본문(ContentControl) + 토스트 + 확인 대화상자 오버레이
├─ Kernel\
│  ├─ Configuration\Models\          AppSettings, BackupRecord(+Manifest), 비교 모델, OperationResult/Progress
│  ├─ Configuration\LogManager\      JSONL 작업 로그(읽기/쓰기/진단 ZIP)
│  └─ GUI\
│     ├─ IUiServices.cs              PageViewModel 베이스 + UI 서비스 계약
│     ├─ MainViewModel.cs            화면 이동, 토스트/대화상자 큐, 테마, 작업 중 표시 (IUiServices 구현)
│     ├─ 00_Dashboard\               집계 카드·최근 백업·14일 막대·상태 점검
│     ├─ 01_Backup\                  방식 선택·예상 규모·진행/취소·결과
│     ├─ 02_Recovery\                달력·날짜별 목록·비교·선택 복원·전체 복원 흐름
│     ├─ 03_History\                 XML 비교 / 작업 로그 / 백업 관리 (탭 3개, VM 3개를 HistoryViewModel 이 묶음)
│     └─ 04_Setting\                 초안(draft) 편집·검증·저장·예약 등록·가져오기
├─ Services\                         비즈니스 로직(아래 3장)
└─ _util\                            공용 부품: 경로·이름·안전 해제·diff, Theme\(라이트/다크/스타일), Component\(VM 베이스·컨버터·Chip·DiffTextBlock 등)
```

## 3. 서비스(Services)

| 서비스 | 역할 |
|---|---|
| `ServiceHub` | 서비스 한 벌 + 현재 설정(`Current`) 보관. `SettingsChanged`/`CatalogChanged`/`BusyChanged` 이벤트로 화면을 갱신시킨다. `BeginOperation()` 으로 "작업 중" 표시. |
| `SettingsService` | JSON 설정 로드/저장(원자적 교체), 기존 PC_BackUp XML 설정 가져오기. |
| `BackupService` | 전체/선별 백업 생성(압축+SHA-256 한 번에), 예상 규모, 검증, 파일명 미리보기, 백업 직후 보존 정책 적용. |
| `BackupCatalogService` | 백업 폴더를 읽어 날짜별 목록 생성(신규/레거시 이름, 폴더 백업 모두 인식). 복사-후-교체 방식이라 UI 스레드가 읽어도 안전. |
| `BackupManifestService` | `.pcbackup-manifest.json`(파일별 SHA-256) 읽기·검증·출처 확인. 기존 PC_BackUp 과 JSON 호환. |
| `RecoveryService` | 복원(전체/선택 파일), 대상 프로세스 찾기·종료·재실행. |
| `RestoreTransaction` | 복원 쓰기를 저널로 기록하고 실패·취소 시 롤백, 비정상 종료 뒤 `RecoverPending()` 으로 복구. |
| `BackupComparisonService` | 현재↔백업 파일 단위 비교, 줄 단위 diff 미리보기. |
| `XmlComparisonService` | 설정 XML 값 단위 비교(현재↔백업, 백업↔백업), 선택 파일을 백업 내용으로 교체(적용 직전 해시 재확인). |
| `RetentionService` | 보존 정책 계획(Plan)·삭제(Apply/DeleteBackup). 최신 백업·방금 만든 백업 보호, 백업 이름 규칙에 맞는 항목만 삭제. |
| `SchedulerService` | `schtasks` 래퍼(등록/해제/조회). 작업 이름 `PC_Backup2.0 AutoBackup`. |
| `CliRunner` | 명령줄 모드(`--backup`, `--retention`, `--verify-latest`) 와 종료 코드. |
| `LockCheckService`, `ArchiveSession` | 사용 중 파일 검사, ZIP 한 번 열어 재사용. |

`_util\OperationCoordinator` 는 이름 있는 전역 세마포어로 같은 원본/백업 경로의 백업·복원·비교가 동시에 돌지 않게 막는다(다른 PC_Backup2.0 인스턴스와도).

## 4. 핵심 흐름

### 백업
`BackupViewModel.StartAsync` → `BackupService.CreateAsync`
1. 설정 스냅샷·검증 → 연결 경로(reparse) 거부 → 파일 수집(백업 폴더 자신 제외)
2. (옵션) 사용 중 파일 검사 → 여유 공간 확인
3. `.pcbackup-pending-<guid>` 임시 이름으로 ZIP 작성(압축 중 SHA-256 계산, manifest 동봉)
4. 작성본을 다시 읽어 검증 → 최종 이름으로 이동(게시). 취소/실패 시 임시 파일 삭제
5. 보존 정책이 켜져 있으면 정리 → `CatalogChanged`

### 복원 (`RecoveryViewModel.RestoreAsync`)
확인(+선택 시 변경 파일 수 비교) → 대상 프로세스 실행 중이면 종료 확인 → (옵션) 안전 백업 `autosafety` → `RecoveryService.RestoreAsync`(출처·SHA-256 검증 후 `RestoreTransaction` 으로 적용) → (옵션) 재실행 → 목록 갱신.
어느 단계에서든 취소하면 원본은 그 시점 상태로 남고, 적용 중 취소·실패는 롤백된다.

### 진행 표시
서비스 → `IProgress<OperationProgress>` → `ProgressTracker`(퍼센트·단계·속도·남은 시간) → View. 여러 단계(안전 백업 + 복원)는 구간 매핑으로 하나의 막대를 쓴다.

### 설정
`SettingViewModel` 은 저장 전까지 복사본(draft)만 고친다. 값이 바뀔 때마다 `AppSettings.Validate()` + 입력 형식 검사를 다시 돌려 오류가 있으면 저장 바의 저장 버튼이 비활성이다. 저장하면 `ServiceHub.SaveSettings` → `SettingsChanged`.

## 5. 데이터 위치

| 항목 | 위치 |
|---|---|
| 설정 | `%LOCALAPPDATA%\PC_Backup2.0\Config\PCBackupSettings.json` |
| 작업 로그 | `%LOCALAPPDATA%\PC_Backup2.0\Config\Logs\pcbackup.jsonl` |
| 복원 저널 | `%LOCALAPPDATA%\PC_Backup2.0\RestoreTransactions\` |
| 임시 | `%LOCALAPPDATA%\PC_Backup2.0\Temp\` |
| 백업 | 사용자가 정한 백업 폴더 (`yyyyMMdd - HHmm[ - 메모][ - 01].zip`, 선별은 `…_files.zip`) |

환경 변수 `PC_BACKUP2_DATA`(또는 코드의 `AppPaths.DataRootOverride`)로 데이터 루트를 바꿀 수 있다. 내부 테스트와 스크린샷 도구는 반드시 이것을 임시 폴더로 돌려 실제 설정을 건드리지 않는다.

## 6. 명령줄(작업 스케줄러용)

```
PC_Backup2.0.exe --backup full|selective [--suffix 이름]
PC_Backup2.0.exe --retention
PC_Backup2.0.exe --verify-latest
PC_Backup2.0.exe --help
```
종료 코드: `0` 성공 · `1` 실패 · `2` 취소 · `64` 사용법 오류. `--` 로 시작하는 알 수 없는 옵션은 창을 띄우지 않고 64 로 끝난다.

## 7. 테마

`_util\Theme\Theme.Light.xaml` / `Theme.Dark.xaml` 은 **같은 브러시 키**를 가진다. `ThemeManager.Apply` 가 `App.xaml` 병합 사전의 0번을 교체하고, 모든 View 는 `DynamicResource` 로 참조하므로 실행 중에도 즉시 바뀐다. 컨트롤 스타일은 `Styles.xaml` 한 곳에 있다.
주의: **Style 키 이름과 Brush 키 이름은 겹치면 안 된다**(`TextMuted` 브러시 vs `TextMutedStyle` 스타일).

## 8. 내부 테스트

`PC_Backup2.0.SelfTest` (콘솔):
- 인자 없이 실행 → 34개 시나리오(서비스 28 + 화면 ViewModel 6). 모두 임시 폴더에서 수행.
- `--shots <폴더> [이름 일부]` → 모든 화면(라이트/다크)을 창 없이 PNG 로 저장하고 XAML 바인딩 오류를 `[바인딩]` 으로 출력.
