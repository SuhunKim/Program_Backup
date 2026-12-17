# RULES — PC_Backup2.0 코딩·작업 규칙 (최종 근거)

기존 `PC_BackUp` 의 RULES.md 를 이 프로젝트(WPF/MVVM)에 맞게 옮긴 것이다. 규칙이 서로 부딪히면 이 문서가 이긴다.

## 1. 언어·프로젝트
- C# **LangVersion 11.0**, 대상 `net10.0-windows`, `Nullable` enable, `ImplicitUsings` enable.
- WPF SDK 는 `System.IO` 를 암묵 using 에서 빼므로 csproj 에 `<Using Include="System.IO" />` 를 둔다.
- 빌드 산출물은 `BaseOutputPath ..\_bin`. 외부 NuGet 패키지는 추가하지 않는다(필요하면 먼저 사용자에게 묻는다).
- 빌드는 경고 0 / 오류 0 을 유지한다.

## 2. 명명
- 멤버 변수: `m_` + 타입 약자(`s` string, `i` int, `d` DateTime, `l` long, `b` bool, `o` 그 외 객체/컬렉션) + 이름. 예: `m_sNameSuffix`, `m_oCts`.
- 지역 변수·매개변수: camelCase. 속성·메서드·클래스: PascalCase. 클래스에 `cl` 같은 접두어를 붙이지 않는다.
- UI 이벤트 핸들러(코드비하인드): `Ui<동작>_<설명>` (예: `UiDrop_FolderList`). UI 가 아닌 이벤트 핸들러: `On<설명>`.
- ViewModel 명령은 `…Command`, 화면 폴더는 `Kernel\GUI\0N_이름\` 안에 `…View.xaml`, `…View.xaml.cs`, `…ViewModel.cs` 3개.

## 3. 문자열
- **문자열 보간(`$"…"`)과 문자열 `+` 연결은 쓰지 않는다.** → `string.Format()`(필요하면 `string.Concat`/`string.Join`).
- XAML 의 `StringFormat` 바인딩은 허용한다.
- 사용자에게 보이는 문구는 한국어, 존댓말("~합니다", "~하세요"). 오류 문구에는 **무엇이 안 됐는지 + 다음에 할 일**을 함께 쓴다.

## 4. 주석·서명
- 새 메서드/주요 블록 앞에 `// [Claude - 2026.12.17] 설명` 형식의 서명 주석을 단다(날짜는 작업일).
- `<summary>` 에는 "무엇을/왜"를 실제로 적는다. 코드를 그대로 옮긴 문장은 쓰지 않는다.

## 5. 구조(MVVM)
- View(.xaml)에 로직을 넣지 않는다. 코드비하인드는 순수 UI 이벤트만.
- ViewModel 은 `Window`·`MessageBox`·파일 대화상자를 직접 쓰지 않는다 → `IUiServices`.
- Services 는 WPF 형식을 쓰지 않는다. 진행률 `IProgress<OperationProgress>`, 취소 `CancellationToken`, 결과 `OperationResult`.
- 오래 걸리는 작업은 `AsyncRelayCommand` 로 실행한다(실행 중 재실행 방지 + 예외를 `ErrorHandler` 로 전달).
- `ObservableCollection` 은 UI 스레드에서만 바꾼다. 다른 스레드의 콜백은 `UiThread.Run`.

## 6. XAML 함정(실제로 겪은 것)
- **읽기 전용 속성에 TwoWay 바인딩 금지.** `ProgressBar.Value` 는 기본이 TwoWay 이므로 반드시 `Mode=OneWay`.
- **Style 키와 Brush 키 이름이 같으면 안 된다.** 스타일 키는 `…Style` 로 끝낸다(`TextMutedStyle`).
- 색은 하드코딩하지 말고 `DynamicResource` 브러시를 쓴다(라이트/다크 모두 동작해야 한다).
- 속성 사이에는 공백이 있어야 한다(`"…"Margin=` 처럼 붙이면 XAML 파싱 오류).

## 7. 안전(백업·복원)
- 원본을 바꾸는 쓰기는 `RestoreTransaction` 을 거친다. 취소·실패 시 롤백되어야 한다.
- 압축/복원은 경로 이탈(`..`)·연결 경로(reparse point)를 거부한다. 삭제는 백업 이름 규칙에 맞는 항목만.
- 복원은 manifest 의 출처(프로젝트명·원본 루트)와 SHA-256 을 확인하고, 불일치하면 원본을 건드리지 않는다.
- 백업은 임시 이름으로 쓰고 검증 후에만 최종 이름으로 게시한다.
- 테스트·도구는 **실제 사용자 데이터 폴더를 건드리지 않는다**(`AppPaths.DataRootOverride`/`PC_BACKUP2_DATA` 를 임시 폴더로).
- 작업 스케줄러 등록(`schtasks`)은 자동 테스트에서 실행하지 않는다(인자 생성만 검증).

## 8. 테스트
- 기능을 바꾸면 `PC_Backup2.0.SelfTest` 에 시나리오를 추가하거나 고치고 **전부 통과**시킨다(서비스는 임시 폴더, 화면은 `FakeUi`).
- 화면을 바꾸면 `--shots` 로 라이트/다크 PNG 를 확인하고 `[바인딩]` 경고가 없어야 한다.
- 실행 방법: `dotnet build PC_Backup2.0.sln` → `_bin\SelfTest\Debug\net10.0-windows\PC_Backup2.0.SelfTest.exe`.

## 9. 문서
- 검증/구현 기록: `docs\review\YYYY-MM-DD_#번호_슬러그_KO.md`. **"확인하지 못한 것" 섹션은 필수**(못 해 본 것을 못 한 대로 적는다).
- 폴더: `docs\review`, `docs\design`, `docs\manual`, `docs\push`, `docs\standards`.
- 파일 인코딩 UTF-8, 줄바꿈 CRLF, 들여쓰기 공백 4칸(`.editorconfig`).

## 10. Git
- 마스터 브랜치를 직접 고치지 않는다(이슈 → 브랜치 → 새 워크트리).
- `git add .` 금지(파일을 지정해서 추가). 커밋·푸시·PR 은 사용자가 요청할 때만.
