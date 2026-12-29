# 데일리 리플렉션 강사용 트레이

Windows x64용 .NET 10 WinForms 앱이다. Microsoft.Playwright 1.66.1과 NAudio 2.2.1을 사용한다. 강의실 PC에서 실행하는 방법은 [사용 안내](사용안내.txt)를 참고한다.

## 저장소 구성

- [DailyReflectionTray.slnx](DailyReflectionTray.slnx)에서 [강사용 앱](DailyReflectionTray/)과 [테스트](Tests/)를 함께 연다.
- [assets/](assets/)에는 아이콘, 로고, 차임벨 1개와 안내 음성 33개가 있다. 빌드할 때 이 폴더의 파일을 사용한다.
- [Tests/api/](Tests/api/)에는 로컬 모의 서버가 사용하는 가상 응답 3개가 있다. 테스트에 실계정은 필요 없다.
- 사용자 계정 파일, 실행 기록, 빌드 결과와 배포 EXE는 Git에서 제외한다.

## 빌드와 게시

.NET 10 SDK가 설치된 Windows에서 저장소 루트로 이동한 뒤 실행한다. 최초 복원에는 NuGet 패키지를 받을 수 있는 환경이 필요하다.

```powershell
dotnet restore DailyReflectionTray.slnx
dotnet build DailyReflectionTray.slnx -c Release --no-restore
dotnet publish DailyReflectionTray/DailyReflectionTray.csproj -c Release --no-restore -o ./artifacts/publish
```

배포할 파일은 `artifacts/publish/DailyReflectionTray.exe` 하나다. .NET 런타임, Playwright 드라이버, 로고, 차임벨과 음성을 포함한다. 실행 시 .NET이 사용자 임시 폴더에 내부 파일을 자동으로 푼다. Google Chrome은 PC에 설치된 버전을 쓴다. 첫 실행 때 현재 Windows 사용자의 시작 프로그램에 원본 EXE 경로를 등록한다. 트레이 메뉴에서 해제하면 다음 실행에도 꺼져 있다. 켠 상태에서 EXE를 옮기면 새 위치에서 한 번 실행해 등록 경로를 갱신한다.

운영 주소는 고정이다. 설정 예시 JSON은 설계 참고용이며 앱이 외부 파일에서 서버 주소나 추첨 비율을 가져오지 않는다.

## 검증

Windows 사용자로 로그인한 세션에서 실행한다. 두 번째 명령은 로컬 모의 서버와 일시적인 Chrome 창을 연다. 실계정이 필요 없고 운영 사이트에 접속하지 않는다.

```powershell
dotnet run --project Tests -c Release --no-build
dotnet run --project Tests -c Release --no-build -- browser
```

- 가상 시간으로 한 주를 1초 단위로 확인한다. 12시 30분은 오전 회고이고 16시 30분과 17시 30분은 오후 회고다. 시작 시각부터 60초 미만에만 소리를 낸다. 뒤늦게 복귀하면 원래 종료 시각과 남은 시간을 표시한다.
- 1,040가지 균등 입력으로 남성 390회, 여성 390회, 희귀 260회와 파일별 균등 분포를 확인한다. 음원 34개를 디코딩한다. 테스트에서는 스피커 출력을 하지 않는다.
- 임시 폴더에서 가상 계정의 DPAPI 저장·교체·삭제를 확인한다. Windows 사용자 프로필을 사용할 수 없는 환경에서는 오류 사유와 종료 코드 1을 반환한다.
- 주 화면 작업 영역의 너비 80%, 높이 72%에 안내창을 배치한다. Chrome은 새로 실행한 프로세스의 창만 보조 화면으로 옮겨 최대화한다. 보조 화면이 여러 대면 왼쪽부터, 없으면 주 화면을 쓴다.
- 인증은 강사(INSTRUCTOR) 계정만 허용한다. 같은 브라우저 컨텍스트에서 로그인, 계정 확인, 페이지 이동을 수행한다. 최초 비밀번호 변경 시 저장된 기존 계정을 지우고 다시 등록하도록 안내한다.

단일 EXE 검증은 새 폴더에 EXE 하나만 복사하고 아래 명령으로 실행한다. 계정, 알림, 스피커를 사용하지 않는다. 종료 코드 0이면 아이콘, 로고, 34개 음원, 내장 드라이버와 오프라인 Chrome 검사가 통과한 것이다. 10~13이면 아이콘·로고·음원 구성·디코딩, 14이면 드라이버, 15이면 Chrome을 확인한다.

```powershell
$check = Start-Process -FilePath '.\DailyReflectionTray.exe' -ArgumentList '--verify-bundle' -WindowStyle Hidden -Wait -PassThru
$check.ExitCode
```

## Git 이전 및 검증 기록 (2026-12-29)

기존 프로젝트는 상위 폴더 이름이 바뀌면 아이콘·음원과 테스트용 JSON을 찾지 못했다. 앱의 리소스 경로를 `../assets`로 바꾸고 테스트는 자체 `api/` 폴더에서 JSON을 복사하도록 수정했다. 기존 v1.0 배포본과 바이트 단위로 대조한 MP3 34개를 저장소에 포함했다. 앱과 테스트의 C# 소스 8개는 원본을 유지했다.

Git에 추가할 파일만 별도 폴더에 복사해 Windows x64, .NET SDK 10.0.401, Chrome 159.0.8154.113 환경에서 확인했다.

- Release 빌드에서 경고·오류가 없었고 단일 EXE 게시 및 `--verify-bundle` 검사를 통과했다.
- 일주일간의 일정, 중복 방지, 음원 34개 디코딩, 가상 계정 저장·교체·삭제, 창 3개 표시 검사를 통과했다.
- 로컬 모의 서버에서 Chrome 로그인, 쿠키 공유와 세션 분리, 역할 및 오류 처리, 보조 모니터 배치를 확인했다.

다른 강의실 PC의 실행 장애는 이 검증에서 재현하지 않았다. 실계정 로그인과 스피커 출력은 현장 확인이 필요하다.

## 기존 v1.0 배포본 확인 기록

Windows 10 빌드 19045, .NET SDK 10.0.405, Chrome 158.0.8127.110에서 Release 빌드와 게시를 확인했다. 두 모니터에서 주 화면 알림 위치와 왼쪽 보조 화면 Chrome 배치를 확인했다. 모의 로그인, 쿠키 격리, 정상 및 최초 비밀번호 변경 경로, 잘못된 역할, 미배정, 로그인 실패, 비활성, 429, 리다이렉트 차단, 계정 불일치 검사를 통과했다.

실제 강사 계정의 현황 목록, 강의실 스피커 음량과 차임벨에서 음성으로 넘어가는 청감, 다른 배포 PC의 실행은 현장 확인이 필요하다.
