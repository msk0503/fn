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
        private readonly HashSet<int> _trackedVirtualPids = new HashSet<int>();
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

        public void StartMonitoring()
        {
            try
            {
                string query = "SELECT * FROM __InstanceCreationEvent WITHIN 0.5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'chrome.exe'";
                _wmiWatcher = new ManagementEventWatcher(new ManagementScope(@"\\.\root\cimv2"), new EventQuery(query));
                _wmiWatcher.EventArrived += OnChromeProcessStarted;
                _wmiWatcher.Start();
            }
            catch
            {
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
                int parentPid = Convert.ToInt32(target["ParentProcessId"]);
                string cmdLine = target["CommandLine"]?.ToString() ?? string.Empty;

                EvaluateProcess(newPid, parentPid, cmdLine);
            }
            catch { }
        }

        private void FallbackPollingLoop()
        {
            var seenPids = new HashSet<int>();
            while (true)
            {
                try
                {
                    using (var searcher = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, CommandLine FROM Win32_Process WHERE Name = 'chrome.exe'"))
                    {
                        foreach (ManagementObject obj in searcher.Get())
                        {
                            int pid = Convert.ToInt32(obj["ProcessId"]);
                            if (seenPids.Add(pid))
                            {
                                int ppid = Convert.ToInt32(obj["ParentProcessId"]);
                                string cmd = obj["CommandLine"]?.ToString() ?? string.Empty;
                                EvaluateProcess(pid, ppid, cmd);
                            }
                        }
                    }
                }
                catch { }
                Thread.Sleep(400);
            }
        }

        private void EvaluateProcess(int newPid, int parentPid, string cmdLine)
        {
            if (_isCleaningUp || !_isVirtualChromeActive()) return;

            // 현재 알려진 가상 데스크톱 루트 PID 동기화
            foreach (int vpid in _getVirtualProcessIds())
            {
                _trackedVirtualPids.Add(vpid);
            }

            // 1. 이미 등록된 가상 프로세스이거나, 부모가 가상 Chrome 프로세스인 경우 -> 자식 프로세스로 편입 후 무시
            if (_trackedVirtualPids.Contains(newPid) || _trackedVirtualPids.Contains(parentPid))
            {
                _trackedVirtualPids.Add(newPid);
                return;
            }

            // 2. 명령줄에 --type= 이 포함된 경우(렌더러/GPU/유틸리티 내부 자식 프로세스) -> 무시
            if (cmdLine.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }

            // 3. 위 조건에 해당하지 않는 순수 브라우저 메인 프로세스(사용자 실행)일 때만 종료 및 History 삭제
            _isCleaningUp = true;
            try
            {
                _onStopVirtualChrome?.Invoke();
                Thread.Sleep(400);
                DeleteChromeHistoryFiles(_profileDirectoryPath);
            }
            finally
            {
                _trackedVirtualPids.Clear();
                _isCleaningUp = false;
            }
        }

        public static void DeleteChromeHistoryFiles(string profileDir)
        {
            if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return;

            string[] historyTargets = {
                "History", "History-journal", "History-wal", "History-shm",
                "Visited Links", "Top Sites", "Top Sites-journal"
            };

            foreach (string fileName in historyTargets)
            {
                string fullPath = Path.Combine(profileDir, fileName);
                for (int retry = 0; retry < 5; retry++)
                {
                    try
                    {
                        if (File.Exists(fullPath)) File.Delete(fullPath);
                        break;
                    }
                    catch { Thread.Sleep(150); }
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
