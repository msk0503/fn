using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopChromeAgent
{
    public class ChromeConflictGuard : IDisposable
    {
        private ManagementEventWatcher _wmiWatcher;
        private readonly Func<bool> _isVirtualChromeActive;
        private readonly Func<HashSet<int>> _getVirtualProcessIds;
        private readonly Action _onForceStopVirtualChrome;
        private readonly string _profileDirectoryPath;
        private readonly HashSet<int> _trackedVirtualPids = new HashSet<int>();
        private int _isCleaningFlag = 0;

        public ChromeConflictGuard(
            Func<bool> isVirtualChromeActive,
            Func<HashSet<int>> getVirtualProcessIds,
            Action onForceStopVirtualChrome,
            string profileDirectoryPath)
        {
            _isVirtualChromeActive = isVirtualChromeActive;
            _getVirtualProcessIds = getVirtualProcessIds;
            _onForceStopVirtualChrome = onForceStopVirtualChrome;
            _profileDirectoryPath = profileDirectoryPath;
        }

        public void StartMonitoring()
        {
            try
            {
                string query = "SELECT * FROM __InstanceCreationEvent WITHIN 0.3 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'chrome.exe'";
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
                Thread.Sleep(300);
            }
        }

        private void EvaluateProcess(int newPid, int parentPid, string cmdLine)
        {
            if (!_isVirtualChromeActive()) return;

            foreach (int vpid in _getVirtualProcessIds())
                _trackedVirtualPids.Add(vpid);

            if (_trackedVirtualPids.Contains(newPid) || _trackedVirtualPids.Contains(parentPid) ||
                cmdLine.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _trackedVirtualPids.Add(newPid);
                return;
            }

            if (Interlocked.CompareExchange(ref _isCleaningFlag, 1, 0) != 0) return;

            Task.Run(() =>
            {
                try
                {
                    _onForceStopVirtualChrome?.Invoke();
                    Thread.Sleep(250);
                    DeleteChromeHistoryFiles(_profileDirectoryPath);
                }
                finally
                {
                    _trackedVirtualPids.Clear();
                    Interlocked.Exchange(ref _isCleaningFlag, 0);
                }
            });
        }

        public static void DeleteChromeHistoryFiles(string profileDir)
        {
            if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return;
            string[] historyTargets = { "History", "History-journal", "History-wal", "History-shm", "Visited Links", "Top Sites", "Top Sites-journal" };

            foreach (string fileName in historyTargets)
            {
                string fullPath = Path.Combine(profileDir, fileName);
                for (int retry = 0; retry < 5; retry++)
                {
                    try { if (File.Exists(fullPath)) File.Delete(fullPath); break; }
                    catch { Thread.Sleep(100); }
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
