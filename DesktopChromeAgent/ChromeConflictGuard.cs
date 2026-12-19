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
        private readonly Func<bool> _isHiddenChromeActive;
        private readonly HashSet<int> _knownPids = new HashSet<int>();
        public event Action OnUserChromeDetected;

        public ChromeConflictGuard(Func<bool> isHiddenChromeActive)
        {
            _isHiddenChromeActive = isHiddenChromeActive;
            try
            {
                foreach (var p in Process.GetProcessesByName("chrome"))
                    _knownPids.Add(p.Id);
            }
            catch { }
        }

        public void StartMonitoring()
        {
            try
            {
                string query = "SELECT * FROM __InstanceCreationEvent WITHIN 0.5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'chrome.exe'";
                _wmiWatcher = new ManagementEventWatcher(new ManagementScope(@"\\.\root\cimv2"), new EventQuery(query));
                _wmiWatcher.EventArrived += (s, e) =>
                {
                    try
                    {
                        var target = (ManagementBaseObject)e.NewEvent["TargetInstance"];
                        int pid = Convert.ToInt32(target["ProcessId"]);
                        string cmd = target["CommandLine"]?.ToString() ?? string.Empty;
                        CheckNewProcess(pid, cmd);
                    }
                    catch { }
                };
                _wmiWatcher.Start();
            }
            catch
            {
                new Thread(FallbackLoop) { IsBackground = true }.Start();
            }
        }

        private void FallbackLoop()
        {
            while (true)
            {
                try
                {
                    using (var searcher = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'chrome.exe'"))
                    {
                        foreach (ManagementObject obj in searcher.Get())
                        {
                            int pid = Convert.ToInt32(obj["ProcessId"]);
                            string cmd = obj["CommandLine"]?.ToString() ?? string.Empty;
                            CheckNewProcess(pid, cmd);
                        }
                    }
                }
                catch { }
                Thread.Sleep(500);
            }
        }

        private void CheckNewProcess(int pid, string cmdLine)
        {
            if (!_knownPids.Add(pid)) return;
            if (!_isHiddenChromeActive()) return;
            if (cmdLine.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) >= 0) return;

            OnUserChromeDetected?.Invoke();
        }

        public static void DeleteChromeHistoryFiles(string profileDir)
        {
            if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return;
            string[] targets = { "History", "History-journal", "History-wal", "History-shm", "Visited Links", "Top Sites", "Top Sites-journal" };
            foreach (string f in targets)
            {
                string p = Path.Combine(profileDir, f);
                for (int i = 0; i < 4; i++) { try { if (File.Exists(p)) File.Delete(p); break; } catch { Thread.Sleep(100); } }
            }
        }

        public void Dispose()
        {
            try { _wmiWatcher?.Stop(); _wmiWatcher?.Dispose(); } catch { }
            _wmiWatcher = null;
        }
    }
}
