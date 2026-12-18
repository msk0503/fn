# DesktopChrome 원격 제어 프로젝트 핸드오프 문서

## 1. 프로젝트 개요 및 목적
- **대상 환경:** Windows 10/11 (.NET Framework 4.8, x64) / 빌드 환경: GitHub Codespaces & GitHub Actions
- **핵심 동작:**
  1. 대상 PC의 기본 데스크톱(`Default`)에 Chrome이 실행 중이 아닐 때, 에이전트(`DesktopChromeAgent.exe`)가 `CreateDesktop("HiddenWorkDesk")`로 격리된 가상 데스크톱을 생성하고 원본 프로필(`last_used`)을 유지한 채 Chrome을 백그라운드 실행합니다.
  2. 사용자가 기본 데스크톱에서 Chrome을 직접 실행하려고 하면 `ChromeConflictGuard`가 이를 실시간 감지해 가상 데스크톱 Chrome을 즉시 강제 종료하고 방문 기록(`History`, `Visited Links` 등)을 삭제한 뒤 사용자 실행을 정상 통과시킵니다.
  3. 외부 제어 서버(`DesktopChromeServer.exe`)에서 TCP 소켓으로 화면 캡처, 마우스 클릭/드래그/휠, 직접 키보드 입력, 한글 붙여넣기(`Ctrl+V`), 원격 텍스트 복사(`Ctrl+C`)를 제어합니다.

## 2. 디렉터리 및 파일 구조
- `DesktopChromeAgent/` (대상 PC 무인 백그라운드 에이전트, `WinExe`)
  - `Program.cs`: TCP 클라이언트 루프, DPI 스케일링 보정(`SetProcessDPIAware`), 단일 인스턴스(`Mutex`) 관리
  - `VirtualChromeEngine.cs`: `CreateDesktop` 생성, `1280x800` 창 크기 고정, `PrintWindow`+`BitBlt` 하이브리드 캡처, 자식 렌더링 창(`Chrome_RenderWidgetHostHWND`) 입력 라우팅
  - `ChromeConflictGuard.cs`: WMI(`__InstanceCreationEvent`) 및 폴링 기반 사용자 Chrome 실행 감지, 비동기 강제 종료 및 `History` 영구 삭제
- `DesktopChromeServer/` (관리자 원격 제어 뷰어, WinForms)
  - `ServerForm.cs`: 실시간 연결 배지(`● 연결됨`), Chrome 상태 배지, 2초 주기 `PING` 하트비트, `StretchImage` 비율 역산 클릭/드래그, 직접 키보드 타이핑, 한글 붙여넣기 및 원격 복사 수신
- `.github/workflows/build-desktop-agent.yml`: `main` 브랜치 푸시 시 Windows 환경 자동 빌드 및 `DesktopChrome-Suite-Win64` 아티팩트 생성

## 3. TCP 통신 프로토콜 명세 (`\n` 줄바꿈 구분)
- **연결 및 상태 확인:** `HELLO|READY|<PC명>`, `PING` -> `PONG|CHROME_ACTIVE` / `PONG|CHROME_IDLE`
- **브라우저 제어:** `LAUNCH|<URL>`, `CLOSE` (창 끄기 + History 삭제), `EXIT` (에이전트 프로세스 완전 종료)
- **화면 및 입력 제어:**
  - `CAPTURE` -> `IMG|<바이트길이>\n` + JPEG 바이너리
  - `CLICK|<X>|<Y>`, `DRAG|<X1>|<Y1>|<X2>|<Y2>`, `WHEEL|<Delta>|<X>|<Y>`
  - `TEXT|<문자열>`, `KEY|<가상키코드>`, `PASTE|<한글문자열>` (STA 클립보드 + `Ctrl+V`)
  - `COPY` -> `CLIP|<Base64인코딩된_복사텍스트>`

## 4. 빌드 및 실행 방법
- **빌드:** `dotnet build DesktopChromeAgent/DesktopChromeAgent.csproj -c Release` 및 `DesktopChromeServer` 동일 빌드 (또는 GitHub Actions 아티팩트 다운로드)
- **서버 실행:** `DesktopChromeServer.exe` 실행 후 포트(`9000`) 입력 및 `서버 시작` 클릭
- **에이전트 실행:** `DesktopChromeAgent.exe <서버IP> 9000`

## 5. 완료된 버그 수정 이력 & 향후 개발 예정(TODO)
- [x] 자식 프로세스(`--type=`) 오탐으로 인한 가상 Chrome 자기 종료 해결
- [x] 연결 해제 시 서버 UI 데드락 제거 (`BeginInvoke` 비동기 전환) 및 에이전트 즉시 종료(`Environment.Exit(0)`)
- [x] 중복 키 입력 제거, `StretchImage` 화면 잘림 해결 및 DPI 인식(`SetProcessDPIAware`) 적용
- [x] 마우스 드래그 선택 및 원격 클립보드 복사(`COPY`) 연동
- [ ] **TODO 1:** 서버 화면 포커스 상태에서 단축키(`Ctrl+C`, `Ctrl+A`) 직접 입력 매핑
- [ ] **TODO 2:** 통신 패킷 AES-256 대칭키 암호화 적용

---
> **AI 연속 작업 안내:** 새로운 대화에서 이 파일을 업로드할 때는 *"이 `PROJECT_HANDOFF.md` 파일과 현재 코드 상태를 기준으로 다음 단계(예: TODO 1)를 80줄 이하 분할 블록으로 이어서 구현하고, 완료 후 `PROJECT_HANDOFF.md`도 최신 상태로 갱신해 줘"*라고 요청하면 즉시 이어서 작업할 수 있습니다.
