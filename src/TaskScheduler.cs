using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace CommandPalette
{
    internal sealed class RunningApplication
    {
        internal readonly int Id;
        internal readonly string Name, Title;
        internal readonly long Started;
        public string Display { get { return Title + "  ·  " + Name + " · PID " + Id; } }
        private static readonly int CurrentProcessId = ReadCurrentProcessId();
        private static readonly object SuspensionLock = new object();
        private static readonly System.Collections.Generic.Dictionary<string, RunningApplication> SuspendedByTool =
            new System.Collections.Generic.Dictionary<string, RunningApplication>();

        private static int ReadCurrentProcessId()
        {
            using (var process = Process.GetCurrentProcess()) return process.Id;
        }

        internal bool CanForce { get { return !Name.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
            !Name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase); } }
        internal bool CanSuspend { get { return CanForce && !Name.Equals("Taskmgr", StringComparison.OrdinalIgnoreCase); } }
        internal bool SuspendedByManager { get { lock (SuspensionLock) return SuspendedByTool.ContainsKey(StateKey); } }
        private string StateKey { get { return Id + ":" + Started; } }

        internal RunningApplication(int id, string name, string title, long started)
        {
            Id = id;
            Name = name;
            Title = title;
            Started = started;
        }

        internal static RunningApplication[] List()
        {
            int current, session;
            using (var process = Process.GetCurrentProcess())
            {
                current = process.Id;
                session = process.SessionId;
            }

            var applications = new List<RunningApplication>();
            foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    if (process.Id == current || process.SessionId != session || process.MainWindowHandle == IntPtr.Zero) continue;
                    string title = process.MainWindowTitle.Trim();
                    if (title.Length > 0)
                        applications.Add(new RunningApplication(process.Id, process.ProcessName, title, process.StartTime.ToFileTimeUtc()));
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return applications.OrderBy(application => application.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(application => application.Id).ToArray();
        }

        internal string Close(bool force)
        {
            if (force)
            {
                if (!CanForce) throw new InvalidOperationException("此应用可使用普通关闭。");
                using (var handle = OpenProcess(0x1001, false, Id))
                {
                    if (handle.IsInvalid)
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == 87) return "该应用已退出";
                        throw new Win32Exception(error);
                    }
                    long created, exited, kernel, user;
                    if (!GetProcessTimes(handle, out created, out exited, out kernel, out user)) throw new Win32Exception();
                    if (created != Started || exited != 0) return "该应用已退出";
                    if (!TerminateProcess(handle, 1)) throw new Win32Exception();
                }
                lock (SuspensionLock) SuspendedByTool.Remove(StateKey);
                return "已强制结束";
            }

            Process process;
            try { process = Process.GetProcessById(Id); }
            catch (ArgumentException) { return "该应用已退出"; }

            using (process)
            {
                try
                {
                    if (process.HasExited || process.StartTime.ToFileTimeUtc() != Started) return "该应用已退出";
                    if (!process.CloseMainWindow())
                    {
                        process.Refresh();
                        if (process.HasExited) return "该应用已退出";
                        throw new InvalidOperationException("未能关闭窗口。应用可能正在显示对话框或缺少操作权限。");
                    }
                    return process.WaitForExit(2500) ? "已关闭" : "已发送关闭请求，请查看应用是否等待保存";
                }
                catch (InvalidOperationException)
                {
                    if (process.HasExited) return "该应用已退出";
                    throw;
                }
            }
        }

        internal string Suspend()
        {
            lock (SuspensionLock)
            {
                if (SuspendedByTool.ContainsKey(StateKey)) return "该应用已经由本工具挂起";
                string result = ChangeSuspendedState(true);
                if (result == "已挂起，程序数据保留在内存中") SuspendedByTool.Add(StateKey, this);
                return result;
            }
        }

        internal string Resume()
        {
            lock (SuspensionLock)
            {
                if (!SuspendedByTool.ContainsKey(StateKey))
                    return "该应用未由本工具挂起";
                string result = ChangeSuspendedState(false);
                if (result == "已恢复" || result == "该应用已退出") SuspendedByTool.Remove(StateKey);
                return result;
            }
        }

        internal static void ForgetExitedApplications(RunningApplication[] active)
        {
            var identities = new System.Collections.Generic.HashSet<string>(active.Select(application =>
                application.Id + ":" + application.Started));
            KeyValuePair<string, RunningApplication>[] candidates;
            lock (SuspensionLock)
            {
                candidates = SuspendedByTool.Where(entry => !identities.Contains(entry.Key)).ToArray();
            }
            foreach (var candidate in candidates)
            {
                if (!candidate.Value.IsStillRunning())
                {
                    lock (SuspensionLock) SuspendedByTool.Remove(candidate.Key);
                }
            }
        }

        private bool IsStillRunning()
        {
            using (var handle = OpenProcess(0x1000, false, Id))
            {
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    return error != 87 && error != 1168;
                }
                long created, exited, kernel, user;
                if (!GetProcessTimes(handle, out created, out exited, out kernel, out user)) return true;
                return created == Started && exited == 0;
            }
        }

        internal static void ResumeAllManagedApplications()
        {
            RunningApplication[] suspended;
            lock (SuspensionLock) suspended = SuspendedByTool.Values.ToArray();
            foreach (var application in suspended)
            {
                try { application.Resume(); }
                catch (Exception ex) { Trace.WriteLine("无法恢复挂起的应用: " + ex); }
            }
        }

        private string ChangeSuspendedState(bool suspend)
        {
            if (!CanSuspend || Id == CurrentProcessId)
                throw new InvalidOperationException("此进程不允许挂起或恢复。");

            using (var handle = OpenProcess(0x1800, false, Id))
            {
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 87 || error == 1168) return "该应用已退出";
                    throw new Win32Exception(error);
                }

                long created, exited, kernel, user;
                if (!GetProcessTimes(handle, out created, out exited, out kernel, out user))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (created != Started || exited != 0) return "该应用已退出";

                bool critical;
                if (!IsProcessCritical(handle, out critical))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (critical) throw new InvalidOperationException("Windows 关键进程不能挂起或恢复。");

                int status = suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle);
                if (status < 0)
                {
                    uint error = RtlNtStatusToDosError(status);
                    throw new Win32Exception(unchecked((int)error));
                }
            }

            return suspend ? "已挂起，程序数据保留在内存中" : "已恢复";
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsProcessCritical(SafeProcessHandle handle, out bool critical);

        [DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(SafeProcessHandle handle);

        [DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(SafeProcessHandle handle);

        [DllImport("ntdll.dll")]
        private static extern uint RtlNtStatusToDosError(int status);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(SafeProcessHandle handle, out long creation, out long exit,
            out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(SafeProcessHandle handle, uint exitCode);
    }

    internal enum TaskAction { Close, Shutdown, Hibernate }

    internal sealed class PendingTask : INotifyPropertyChanged
    {
        internal readonly TaskAction Action;
        internal readonly RunningApplication Application;
        internal readonly bool Force;
        internal readonly DateTimeOffset Due;

        internal PendingTask(TaskAction action, DateTimeOffset due, RunningApplication application = null, bool force = false)
        {
            Action = action;
            Due = due;
            Application = application;
            Force = force;
        }

        public string Name
        {
            get
            {
                if (Action == TaskAction.Shutdown) return "关机";
                if (Action == TaskAction.Hibernate) return "休眠";
                return (Force ? "强制结束 · " : "关闭 · ") + Application.Title;
            }
        }

        public string TimeLabel
        {
            get
            {
                var remaining = Due - DateTimeOffset.UtcNow;
                var seconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
                return Due.ToLocalTime().ToString("MM-dd HH:mm:ss") + "   ·   剩余 " +
                    (seconds / 60).ToString("D2") + ":" + (seconds % 60).ToString("D2");
            }
        }

        internal void Tick()
        {
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("TimeLabel"));
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class TaskScheduler : IDisposable
    {
        internal readonly ObservableCollection<PendingTask> Queue = new ObservableCollection<PendingTask>();
        private readonly DispatcherTimer timer;
        private readonly Func<TaskAction, string> power;
        private bool executingPower, disposed;
        internal event Action<string, bool> Finished;

        internal TaskScheduler(Func<TaskAction, string> power = null)
        {
            this.power = power ?? RunPowerAction;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (sender, args) => DispatchDue(DateTimeOffset.UtcNow);
        }

        internal string Schedule(PendingTask task)
        {
            if (task.Action == TaskAction.Close)
            {
                if (Queue.Any(job => job.Action == TaskAction.Close &&
                    job.Application.Id == task.Application.Id && job.Application.Started == task.Application.Started))
                    return "此应用已有待执行的关闭任务。";
            }
            else if (executingPower || Queue.Any(job => job.Action != TaskAction.Close))
                return "已有系统电源任务，请先取消它。";

            int index = 0;
            while (index < Queue.Count && Queue[index].Due <= task.Due) index++;
            Queue.Insert(index, task);
            timer.Start();
            return null;
        }

        internal void Cancel(PendingTask task)
        {
            Queue.Remove(task);
            if (Queue.Count == 0) timer.Stop();
        }

        internal void DispatchDue(DateTimeOffset now)
        {
            while (Queue.Count > 0 && Queue[0].Due <= now)
            {
                var task = Queue[0];
                Cancel(task);
                Execute(task);
            }
            foreach (var task in Queue) task.Tick();
        }

        internal async void Execute(PendingTask task)
        {
            if (disposed) return;
            if (task.Action != TaskAction.Close) executingPower = true;
            try
            {
                string result = await Task.Run(() => task.Action == TaskAction.Close
                    ? task.Application.Close(task.Force) : power(task.Action));
                if (!disposed && Finished != null) Finished(task.Name + " · " + result, false);
            }
            catch (Exception ex)
            {
                if (!disposed && Finished != null) Finished(task.Name + "失败 · " + ex.Message, true);
            }
            finally
            {
                if (task.Action != TaskAction.Close) executingPower = false;
            }
        }

        internal static bool HibernateAvailable() { return IsPwrHibernateAllowed(); }

        private static string RunPowerAction(TaskAction action)
        {
            if (action == TaskAction.Hibernate && !HibernateAvailable())
                throw new InvalidOperationException("Windows 当前未启用休眠。");
            string arguments = action == TaskAction.Hibernate ? "/h" : "/s /t 0";
            string shutdown = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
            using (var process = Process.Start(new ProcessStartInfo(shutdown, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            }))
            {
                string detail = process.StandardError.ReadToEnd().Trim();
                process.WaitForExit();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException(detail.Length > 0 ? detail : "Windows 错误 " + process.ExitCode);
            }
            return "请求已发送";
        }

        public void Dispose()
        {
            disposed = true;
            timer.Stop();
            RunningApplication.ResumeAllManagedApplications();
            Queue.Clear();
        }

        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool IsPwrHibernateAllowed();
    }
}
