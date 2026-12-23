# DesktopChrome 원격 제어 및 가상 데스크톱 자동화 시스템

## 1. 프로젝트 개요 및 핵심 기능
- **대상 환경:** Windows 10 / 11 (.NET Framework 4.8, x64) / CI 빌드: GitHub Actions (`windows-latest`)
- **가상 데스크톱 격리 실행:** 기본 데스크톱(`Default`)에 Chrome이 없을 때 `CreateDesktop("HiddenWorkDesk")`로 격리된 가상 데스크톱을 생성하고 원본 프로필(`last_used`)을 유지한 채 백그라운드 실행합니다.
- **사용자 실행 우선권 및 흔적 자동 삭제:** 사용자가 기본 데스크톱에서 Chrome을 직접 실행하면 `ChromeConflictGuard`가 실시간 감지해 가상 데스크톱 Chrome을 즉시 종료하고 방문 기록(`History`, `Visited Links` 등)을 삭제한 뒤 사용자 실행을 통과시킵니다.
- **종단간 AES-256 통신 및 설정 암호화:**
  - 모든 TCP 명령과 바이너리 JPEG 화면 패킷은 `[4바이트 길이 + 16바이트 랜덤 IV + AES-256-CBC 암호문]`으로 전송됩니다.
  - 서버 접속 정보는 평문 대신 **AES-256-CBC + HMAC-SHA256 무결성 검증**이 적용된 `agent_config.dat` 파일로 저장됩니다.

## 2. 디렉터리 및 파일 구조
- `DesktopChromeAgent/` (대상 PC 무인 백그라운드 에이전트, `WinExe`)
  - `Program.cs`: `agent_config.dat` 2단계 탐색(1순위: 실행 폴더 → 2순위: `%LocalAppData%\DesktopChromeAgent\`), DPI 스케일링 보정(`SetProcessDPIAware`), 암호화 TCP 클라이언트 루프
  - `PacketCrypto.cs`: 통신 패킷 AES-256 암복호화 및 설정 파일 HMAC+AES-256 암복호화 모듈
  - `VirtualChromeEngine.cs`: `CreateDesktop` 생성, `1280x800` 해상도 고정, `PrintWindow`+`BitBlt` 하이브리드 캡처, 마우스 클릭/드래그/휠, 직접 타이핑, 한글 붙여넣기(`PASTE`), 부분/전체 복사(`COPY`/`COPYALL`)
  - `ChromeConflictGuard.cs`: WMI(`__InstanceCreationEvent`) 및 폴링 기반 사용자 Chrome 실행 감지, 비동기 강제 종료 및 `History` 영구 삭제
- `DesktopChromeServer/` (관리자 원격 제어 뷰어, WinForms)
  - `ServerForm.cs`: 실시간 연결 배지(`● 연결됨`), Chrome 상태 배지, `설정파일생성` 팝업, `StretchImage` 비율 역산 마우스 제어, 직접 키보드 타이핑, `전체복사 저장` 자동 파일 생성
  - `PacketCrypto.cs`: 에이전트와 동일한 AES-256 + HMAC 암호화 모듈

## 3. 암호화 TCP 통신 프로토콜 명세 (AES-256-CBC 프레이밍)
- **연결 및 상태:** `HELLO|READY|<PC명>`, `PING` → `PONG|CHROME_ACTIVE` / `PONG|CHROME_IDLE`
- **브라우저 제어:** `LAUNCH|<URL>`, `CLOSE` (창 종료 + History 삭제), `EXIT` (에이전트 즉시 종료)
- **화면 및 입력 제어:**
  - `CAPTURE` → `IMG|` 헤더 + JPEG 바이너리
  - `CLICK|<X>|<Y>`, `DRAG|<X1>|<Y1>|<X2>|<Y2>`, `WHEEL|<Delta>`
  - `TEXT|<영문/기호>`, `KEY|<가상키코드>`, `PASTE|<한글문자열>`
  - `COPY` → `CLIP|<Base64>` (서버 클립보드 즉시 복사)
  - `COPYALL` → `CLIPALL|<Base64>` (서버 실행 경로 내 `<클라이언트PC명>\<yyyyMMdd_HHmmss>.txt` 자동 저장)

## 4. 설정 파일 생성 및 실행 방법
1. **암호화 설정 파일(`agent_config.dat`) 생성:** `DesktopChromeServer.exe` 상단의 **`설정파일생성`** 버튼을 눌러 `서버IP:포트`를 입력하면 서버 실행 폴더에 `agent_config.dat`가 생성됩니다.
2. **에이전트 배포 및 실행:** 생성된 `agent_config.dat`를 `DesktopChromeAgent.exe`와 같은 폴더 또는 `%LocalAppData%\DesktopChromeAgent\` 경로에 배치한 뒤 `DesktopChromeAgent.exe`를 실행합니다.
3. **전체 텍스트 저장 확인:** 원격 Chrome 제어 중 **`전체복사 저장`** 버튼을 누르면 서버 프로그램 위치 아래 `<클라이언트PC명>\<yyyyMMdd_HHmmss>.txt` 파일로 자동 저장됩니다.

## 5. 완료된 구현 이력 및 향후 예정(TODO)
- [x] 메일 수신자(To/CC) 다수일 때 '세부정보 표시(Show details)' 자동 펼침 및 HelpText 툴팁 내 숨겨진 이메일 주소(@) 추출 저장
- [x] 고배율(150%~250%) 환경에서 북마크·레이아웃 축소 현상 방지를 위해 창 크기를 대상 PC 전체 모니터 해상도(PrimaryScreen.Bounds)와 1:1 동기화
- [x] 고배율(150%~200%) 디스플레이 환경에서 브라우저 확대/잘림 방지를 위한 --force-device-scale-factor=1 및 1366x768 표준 해상도 고정
- [x] 투명 레이어드 창 스타일 재설정 방지를 위한 250ms 주기 상시 감시 워치독(StartStealthWatchdog) 적용
- [x] GetClientRect 기반 클라이언트 영역 정밀 캡처(PW_CLIENTONLY) 및 대상 모니터 해상도 자동 맞춤으로 확대/잘림 현상 해결
- [x] 고해상도(4K/대형 모니터) 대상 PC 대응을 위한 서버 DPI 인식 및 Zoom 비율 전체 맞춤·레터박스 좌표 보정(MapToImageCoords)
- [x] Gmail 작업 메뉴(더보기/삭제/음소거) 오탐 클릭 차단 및 HTML 저장 중 스트리밍 일시 양보(_isBusyTransfer)로 연결 끊김 제거
- [x] 대용량 메일 스레드 펼침 추출 시 소켓 ReadTimeout(60초) 확장 및 추출 속도·용량 상한(1.5MB) 최적화로 연결 끊김 해결
- [x] 주고받은 답장 스레드 내 접힌 대화 묶음(모두 펼치기, N개 더보기) 및 모든 '...' 잘린 내용 자동 펼침 후 저장
- [x] 웹메일 중첩 iframe 포함 전체 Document TextPattern 및 노드 순회 경량 HTML 양식 저장 구현
- [x] 9222 포트 비개방 환경 전용 Ctrl+U(AttachThreadInput) HTML 추출 및 스크립트·Base64 제거 최소 용량 저장
- [x] 상단 탭 바(+ 새 탭)·주소창 직접 클릭 및 키보드 입력 복원 (사용자 미이용 시간대 전용 제어 최종 완성)
- [x] 사용자 브라우저 활성 감시(IsUserUsingBrowser)로 이용 중 원격 이벤트 자동 중지·사용자 화면 전환 및 하단 상태 바 배치
- [x] 투명 레이어드 창 활성 상태에서 재실행(LAUNCH) 시 현재 탭 주소창(Ctrl+L)으로 URL 이동 및 상단 탭 바(+) 오작동 클릭 차단
- [x] ITaskbarList COM 연동으로 작업 표시줄 아이콘 완전 제거 및 UIAutomation 직접 요소 실행(InvokePattern) 및 SetForegroundWindow 제거로 사용자 타이핑 커서 보존
- [x] 에이전트 접속 시 및 브라우저 종료(`창 끄기 + 정리`) 후 대상 PC 전체 데스크톱 화면 실시간 모니터링 자동 전환
- [x] Chrome 및 Microsoft Edge(`msedge.exe`) 듀얼 지원 및 기본 데스크톱 Chrome 실행 여부에 따른 하이브리드 분기(가상 데스크톱 격리 vs 투명 레이어드(WS_EX_LAYERED Alpha=1, 클릭 통과) 새 창 숨김) 및 UIAutomation 전체 노드 순회 텍스트 추출(CopyAllPageText) 및 ScrollPattern 격리 스크롤 적용
- [x] 자식 프로세스(`--type=`) 필터링 및 비동기 WMI 감시로 교착 상태(Deadlock) 해결
- [x] DPI 인식(`SetProcessDPIAware`) 및 `1280x800` 고정으로 캡처 화면 잘림 해결
- [x] 드래그 텍스트 선택(`COPY`), 전체 페이지 복사 및 날짜·시간별 파일 자동 저장(`COPYALL`)
- [x] 통신 패킷 AES-256 암호화 및 `agent_config.dat` HMAC+AES-256 2단계 경로 탐색 적용
- [ ] **TODO 1:** 서버 화면 포커스 상태에서 단축키(`Ctrl+C`, `Ctrl+A`) 직접 입력 매핑
- [ ] **TODO 2:** 다중 클라이언트 동시 접속 탭/목록 전환 지원

---
> **AI 연속 작업 안내:** 새 대화창에서 이 `README.md`(또는 `PROJECT_HANDOFF.md`)를 업로드한 뒤 *"이 문서의 구조와 완료 이력을 기준으로 다음 TODO를 80줄 이하 분할 블록으로 구현하고 문서도 함께 갱신해 줘"*라고 요청하시면 즉시 이어서 작업할 수 있습니다.
