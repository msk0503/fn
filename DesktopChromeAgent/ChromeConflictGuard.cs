using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Threading;

namespace DesktopChromeAgent
{
    public class ChromeConflictGuard : IDisposable
    {
        private ManagementEventWatcher _wmiWatcher;
        private readonly Func<bool> _isVirtualChromeActive;
        private readonly Func<HashSet<int>> _getVirtualProcessIds;
        private readonly Action _onStopVirtualChrome;
        private readonly string _profileDirectoryPath;
        private bool _isCleaningUp = false;

        public ChromeConflictGuard(
            Func<bool> isVirtualChromeActive,
            Func<HashSet<int>> getVirtualProcessIds,
            Action onStopVirtualChrome,
            string profileDirectoryPath)
        {
            _isVirtualChromeActive = isVirtualChromeActive;
            _getVirtualProcessIds = getVirtualProcessIds;
            _onStopVirtualChrome = onStopVirtualChrome;
            _profileDirectoryPath = profileDirectoryPath;
        }

        // 1. 기본 데스크톱의 chrome.exe 실행 감시 시작
        public void StartMonitoring()
        {
            try
            {
                // 일반 사용자 권한에서도 작동하는 WMI 프로세스 생성 감시 쿼리 (0.5초 간격)
                string query = "SELECT * FROM __InstanceCreationEvent WITHIN 0.5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'chrome.exe'";
                _wmiWatcher = new ManagementEventWatcher(new ManagementScope(@"\\.\root\cimv2"), new EventQuery(query));
                _wmiWatcher.EventArrived += OnChromeProcessStarted;
                _wmiWatcher.Start();
            }
            catch
            {
                // WMI 제한 환경 대비 백그라운드 폴링 스레드 폴백
                Thread pollThread = new Thread(FallbackPollingLoop) { IsBackground = true };
                pollThread.Start();
            }
        }

        private void OnChromeProcessStarted(object sender, EventArrivedEventArgs e)
        {
            try
            {
                var target = (ManagementBaseObject)e.NewEvent["TargetInstance"];
                int newPid = Convert.ToInt32(target["ProcessId"]);
                EvaluateAndCleanupIfUserLaunch(newPid);
            }
            catch { }
        }

        private void FallbackPollingLoop()
        {
            var knownPids = new HashSet<int>();
            while (true)
            {
                try
                {
                    foreach (var p in Process.GetProcessesByName("chrome"))
                    {
                        if (knownPids.Add(p.Id))
                        {
                            EvaluateAndCleanupIfUserLaunch(p.Id);
                        }
                    }
                }
                catch { }
                Thread.Sleep(400);
            }
        }

        // 2. 사용자가 기본 데스크톱에서 실행한 Chrome인지 판별 후 가상 Chrome 종료 및 History 삭제
        private void EvaluateAndCleanupIfUserLaunch(int newPid)
        {
            if (_isCleaningUp || !_isVirtualChromeActive()) return;

            var virtualPids = _getVirtualProcessIds();
            if (virtualPids.Contains(newPid)) return; // 가상 데스크톱 내부 자식 프로세스는 무시

            _isCleaningUp = true;
            try
            {
                // 가상 데스크톱 Chrome 즉시 종료 (파일 잠금 해제)
                _onStopVirtualChrome?.Invoke();

                // OS 커널이 SQLite 파일 핸들을 반환할 시간 확보
                Thread.Sleep(400);

                // 방문 기록(History) 및 연관 인덱스 파일 삭제
                DeleteChromeHistoryFiles(_profileDirectoryPath);
            }
            finally
            {
                _isCleaningUp = false;
            }
        }

        // 3. History 및 저널 파일 영구 삭제
        public static void DeleteChromeHistoryFiles(string profileDir)
        {
            if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return;

            string[] historyTargets = {
                "History",
                "History-journal",
                "History-wal",
                "History-shm",
                "Visited Links",
                "Top Sites",
                "Top Sites-journal"
            };

            foreach (string fileName in historyTargets)
            {
                string fullPath = Path.Combine(profileDir, fileName);
                for (int retry = 0; retry < 5; retry++)
                {
                    try
                    {
                        if (File.Exists(fullPath))
                        {
                            File.Delete(fullPath);
                        }
                        break;
                    }
                    catch
                    {
                        Thread.Sleep(150);
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_wmiWatcher != null)
            {
                try { _wmiWatcher.Stop(); _wmiWatcher.Dispose(); } catch { }
                _wmiWatcher = null;
            }
        }
    }
}
