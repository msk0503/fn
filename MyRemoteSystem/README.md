# 🛡️ MyRemoteSystem (다중 클라이언트 원격 관리 및 파일 제어 시스템)

## 1. 프로젝트 구조 (.NET 10)
```text
MyRemoteSystem/
 ├── SharedProtocol/       # 공용 통신 패킷 규약 및 AES-256 암호화 모듈
 │    └── PacketProtocol.cs
 ├── ServerApp/            # 대면부 관리자 서버 (웹 관제 대시보드 + TCP 제어 서버)
 │    └── Program.cs
 ├── ClientApp/            # 비대면부 무인 백그라운드 클라이언트 (WinExe)
 │    └── Program.cs
 └── publish_final/        # Windows 10/11 64비트 단독 실행 빌드 결과물
      ├── Server/ServerApp.exe
      └── Client/ClientApp.exe
```

## 2. 핵심 구현 기능
* **실시간 패킷 암호화**: 모든 송수신 패킷(`PacketHelper`) 및 배포용 설정 파일(`server.cfg`)에 **AES-256 + 무작위 IV** 암호화 적용
* **스레드 안전 송신**: `SemaphoreSlim` 송신 잠금으로 파일 전송과 디렉터리 탐색/쉘 명령의 동시 충돌 방지
* **대면부 관제 대시보드 (`http://localhost:8080`)**:
  * 접속 클라이언트 현황 카드 (PC 이름 기반 ID, OS, IP, 접속 시간 표시)
  * **원격 파일 탐색기 탭**: 전체 드라이브 및 하위 디렉터리 최신순(`LastWriteTime`) 정렬, 실시간 검색, 업로드, ID별 폴더(`ServerDownloads/<ID>/`) 자동 저장 다운로드, 삭제
  * **원격 쉘 터미널 탭**: 실시간 명령어 실행(`UTF-8`), 빠른 명령어 칩, 명령어 히스토리(`↑`/`↓`) 지원
  * **접속 이력 기록**: `connection_history.log` 파일 자동 누적 및 대시보드에서 즉시 다운로드
* **비대면부 무인 클라이언트 (`ClientApp.exe`)**:
  * 콘솔 창 없는 백그라운드 실행(`WinExe`), 서버 단절 시 5초 주기 자동 재접속, 실행 폴더 로그 미생성

## 3. Windows 10/11 배포 및 운영 방법
1. **서버 실행**: `ServerApp.exe` 실행 후 브라우저에서 `http://localhost:8080` 접속 (방화벽 인바운드 **TCP 9000번** 허용 필요)
2. **설정 파일 발급**: 대시보드 상단에서 `서버IP:9000` 입력 후 `server.cfg` 다운로드
3. **클라이언트 배포**: `ClientApp.exe`와 `server.cfg`를 동일 폴더에 배치 후 실행

## 4. Windows x64 최종 빌드 명령어
```bash
dotnet publish ServerApp/ServerApp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o ./publish_final/Server
dotnet publish ClientApp/ClientApp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o ./publish_final/Client
```
