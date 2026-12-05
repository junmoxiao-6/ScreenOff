// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 junmoxiao-6

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace ScreenOffTool
{
    /// <summary>
    /// 熄屏后定时关机。
    ///
    /// 安全原则：宁可少关一次，也不能在用户已经回来的情况下把人机器关了。
    /// 因此判断"用户是否回来"只看用户信号——键鼠输入、会话解锁，
    /// 而不是"屏幕是否亮着"：后台程序（下载、渲染、同步）会把屏幕点亮，
    /// 那种情况既不该让屏幕一直亮着，也不该把已经排好的关机撤掉。
    /// 所以屏幕亮起由 WakeGuard 负责压回，这里只在到点前做一次安全复核。
    /// </summary>
    internal static class ShutdownScheduler
    {
        private static readonly object Gate = new object();
        private static Timer _timer;
        private static DateTime _due;

        /// <summary>试运行：只记日志，不真的关机（--dryrun 打开，便于自测）。</summary>
        public static bool DryRun { get; set; }

        public static bool IsPending
        {
            get { lock (Gate) { return _timer != null; } }
        }

        public static DateTime DueAt
        {
            get { lock (Gate) { return _due; } }
        }

        /// <summary>熄屏之后调用。minutes &lt;= 0 表示不启用。</summary>
        public static void Schedule(int minutes)
        {
            Cancel("重新计划");

            if (minutes <= 0) return;

            lock (Gate)
            {
                _due = DateTime.Now.AddMinutes(minutes);
                // 头 10 秒不检查：熄屏指令刚发出去，屏幕状态还在过渡
                _timer = new Timer(Tick, null, 10000, 2000);
            }

            Log.Write("已计划关机：" + _due.ToString("HH:mm:ss") + "（熄屏 " + minutes + " 分钟后）");
        }

        public static void Cancel(string reason)
        {
            Timer t;
            lock (Gate)
            {
                t = _timer;
                _timer = null;
            }

            if (t == null) return;
            t.Dispose();
            Log.Write("已取消关机计划：" + reason);
        }

        private static void Tick(object state)
        {
            DateTime due;
            lock (Gate)
            {
                if (_timer == null) return;
                due = _due;
            }

            if (DateTime.Now < due) return;

            // 到点前的安全复核：屏幕亮着 + 近 2 分钟有真实用户动作 → 人还在，撤掉
            // 屏幕亮但没有用户动作 → 是后台程序点亮的，照常关机
            if (ScreenController.IsDisplayOn())
            {
                double idleSeconds = ScreenController.LastInputAge.TotalSeconds;
                if (ScreenController.TestIgnoreInput)
                {
                    Log.Write("自测：忽略用户在场判定，继续关机");
                }
                else if (idleSeconds < 120 || WakeGuard.IsUserPresent(2))
                {
                    Cancel("屏幕亮且近期有用户操作，判定人还在");
                    return;
                }
                else
                {
                    Log.Write("屏幕被程序点亮（近 2 分钟无键鼠输入），照常执行关机");
                }
            }

            lock (Gate)
            {
                if (_timer != null)
                {
                    _timer.Dispose();
                    _timer = null;
                }
            }
            WakeGuard.Stop("即将关机");
            ExecuteShutdown();
        }

        private static void ExecuteShutdown()
        {
            if (DryRun)
            {
                Log.Write("试运行：本应执行关机，已跳过");
                return;
            }

            Log.Write("执行关机");

            try
            {
                if (EnablePrivilege("SeShutdownPrivilege"))
                {
                    uint flags = Native.SHUTDOWN_FORCE_OTHERS | Native.SHUTDOWN_FORCE_SELF;
                    uint reason = Native.SHTDN_REASON_FLAG_PLANNED;
                    if (Native.InitiateShutdownW(null, null, 0, flags, reason))
                    {
                        Log.Write("关机指令已下发（InitiateShutdown）");
                        return;
                    }
                    Log.Write("InitiateShutdown 失败，err=" + Marshal.GetLastWin32Error());
                }
                else
                {
                    Log.Write("获取关机权限失败，改用 shutdown.exe");
                }
            }
            catch (Exception ex)
            {
                Log.Write("InitiateShutdown 异常：" + ex.Message);
            }

            // 兜底：系统自带的关机命令
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("shutdown.exe", "/s /t 0 /f");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                Process.Start(psi);
                Log.Write("已改用 shutdown.exe 执行关机");
            }
            catch (Exception ex)
            {
                Log.Write("shutdown.exe 启动失败：" + ex.Message);
            }
        }

        private static bool EnablePrivilege(string name)
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!Native.OpenProcessToken(Native.GetCurrentProcess(),
                        Native.TOKEN_ADJUST_PRIVILEGES | Native.TOKEN_QUERY, out token))
                    return false;

                Native.LUID luid;
                if (!Native.LookupPrivilegeValue(null, name, out luid)) return false;

                Native.TOKEN_PRIVILEGES tp = new Native.TOKEN_PRIVILEGES();
                tp.PrivilegeCount = 1;
                tp.Privilege.Luid = luid;
                tp.Privilege.Attributes = Native.SE_PRIVILEGE_ENABLED;

                if (!Native.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                    return false;

                // AdjustTokenPrivileges 返回 true 也可能没生效，要查 LastError
                return Marshal.GetLastWin32Error() == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero) Native.CloseHandle(token);
            }
        }
    }
}
