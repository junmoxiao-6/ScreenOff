// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 junmoxiao-6

using System;
using System.Threading;
using Microsoft.Win32;

namespace ScreenOffTool
{
    /// <summary>
    /// 唤醒守护：熄屏之后，如果有后台程序（下载、渲染、备份、同步客户端……）
    /// 把屏幕点亮，这里负责再把屏幕压回去，并且不打断已经排好的自动关机。
    ///
    /// 判定思路：屏幕亮着时，区分「谁点亮的」。
    ///   · 键鼠输入 / 会话解锁  → 用户回来了：立刻收手，并取消关机。
    ///   · 两者都没有          → 程序点亮的：宽限几秒后重新熄屏，关机倒计时继续。
    ///
    /// 防止「唤不醒」的两道保险：
    ///   1. 每次熄屏后紧接着又被点亮（15 秒内），判定为有人在操作，暂停压回 150 秒。
    ///   2. 解锁事件一律视为用户回来，立即彻底停手。
    /// </summary>
    internal static class WakeGuard
    {
        private static readonly object Gate = new object();

        private static int _generation;
        private static volatile bool _running;
        private static bool _watchInstalled;

        private static DateTime _lastUserSignal = DateTime.MinValue;
        private static DateTime _lastReoff = DateTime.MinValue;
        private static DateTime _pauseUntil = DateTime.MinValue;
        private static int _reoffCount;

        /// <summary>15 秒内二次点亮 → 认为有人在操作，暂停压回这么久。</summary>
        private const int PauseSeconds = 150;

        /// <summary>单次守护最多压回多少次，防止和某个顽固程序来回打架。</summary>
        private const int MaxReoff = 30;

        public static bool IsRunning { get { return _running; } }

        public static int ReoffCount { get { return _reoffCount; } }

        /// <summary>最近一段时间内是否出现过明确的用户信号（键鼠 / 解锁）。</summary>
        public static bool IsUserPresent(double withinMinutes)
        {
            return (DateTime.Now - _lastUserSignal).TotalMinutes < withinMinutes;
        }

        public static void NotifyUserSignal(string why)
        {
            _lastUserSignal = DateTime.Now;
            Log.Write("用户信号：" + why);
        }

        /// <summary>订阅会话解锁事件。进程内只需一次。</summary>
        public static void InstallSessionWatch()
        {
            if (_watchInstalled) return;
            _watchInstalled = true;
            try
            {
                SystemEvents.SessionSwitch += OnSessionSwitch;
                Log.Write("已订阅会话解锁事件");
            }
            catch (Exception ex)
            {
                Log.Write("订阅会话事件失败：" + ex.Message);
            }
        }

        private static void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason != SessionSwitchReason.SessionUnlock) return;

            _lastUserSignal = DateTime.Now;

            if (!_running) return;
            Log.Write("检测到解锁，用户已返回，停止守护并取消关机");
            Stop("会话解锁");
            ShutdownScheduler.Cancel("会话解锁，用户已返回");
        }

        /// <summary>熄屏之后调用，起一个守护线程。</summary>
        public static void Start(AppConfig cfg)
        {
            if (cfg == null) return;

            if (!cfg.ReOffAfterTaskWake)
            {
                Stop("未开启「程序唤醒后自动熄屏」");
                return;
            }

            InstallSessionWatch();

            int gen;
            lock (Gate)
            {
                _generation++;
                gen = _generation;
                _running = true;
                _reoffCount = 0;
                _lastReoff = DateTime.MinValue;
                _pauseUntil = DateTime.MinValue;
            }

            Thread th = new Thread(delegate () { Loop(gen, cfg); });
            th.IsBackground = true;
            th.Name = "ScreenOffWakeGuard";
            th.Start();
        }

        public static void Stop(string reason)
        {
            bool was;
            lock (Gate)
            {
                was = _running;
                _running = false;
                _generation++;
            }
            if (was) Log.Write("唤醒守护停止：" + reason);
        }

        /// <summary>
        /// 命令行模式下（--off-now）没有消息循环，主线程必须等守护和关机都结束再退出，
        /// 否则进程一退，守护线程就跟着没了。
        /// </summary>
        public static void WaitUntilIdle(TimeSpan max)
        {
            DateTime stop = DateTime.Now.Add(max);
            while (DateTime.Now < stop)
            {
                if (!_running && !ShutdownScheduler.IsPending) return;
                Thread.Sleep(500);
            }
            Log.Write("命令行模式等待超时，退出");
        }

        private static bool IsCurrent(int gen)
        {
            return _running && _generation == gen;
        }

        private static void Loop(int gen, AppConfig cfg)
        {
            bool locked = cfg.LockBeforeOff;
            // 锁屏模式下键鼠输入不一定能被本进程看到，宽限给长一点，避免抢正在输密码的手
            double grace = locked ? 3.0 : 1.5;
            uint baseline = ScreenController.LastInputTick();

            DateTime started = DateTime.Now;
            DateTime hardStop = started.AddHours(8);
            if (ShutdownScheduler.IsPending)
            {
                // 有关机计划时，至少守到关机时刻之后
                DateTime dueStop = ShutdownScheduler.DueAt.AddMinutes(15);
                if (dueStop > hardStop) hardStop = dueStop;
            }

            bool lit = false;
            DateTime graceEnd = DateTime.MaxValue;

            Log.Write("唤醒守护已启动（" + (locked ? "锁屏模式" : "不锁屏模式")
                      + "，宽限 " + grace + " 秒，最长到 " + hardStop.ToString("HH:mm") + "）");

            while (true)
            {
                if (!IsCurrent(gen)) return;

                if (DateTime.Now > hardStop)
                {
                    Log.Write("唤醒守护到达时限，退出（累计压回 " + _reoffCount + " 次）");
                    return;
                }

                // 真实键鼠输入 = 用户回来
                if (ScreenController.InputChangedSince(baseline))
                {
                    _lastUserSignal = DateTime.Now;
                    Stop("检测到键鼠输入");
                    ShutdownScheduler.Cancel("检测到键鼠输入，用户已返回");
                    Log.Write("检测到键鼠输入，守护结束（期间自动熄屏 " + _reoffCount + " 次）");
                    return;
                }

                bool on = ScreenController.IsDisplayOn();

                if (!on)
                {
                    lit = false;
                    graceEnd = DateTime.MaxValue;
                }
                else if (!lit)
                {
                    lit = true;
                    graceEnd = DateTime.Now.AddSeconds(grace);
                    if (DateTime.Now >= _pauseUntil)
                        Log.Write("屏幕亮起，宽限 " + grace + " 秒观察是否有人操作");
                }
                else if (DateTime.Now >= graceEnd)
                {
                    if (DateTime.Now < _pauseUntil)
                    {
                        // 冷却中：可能有人正在用，先不压
                    }
                    else if (_lastReoff != DateTime.MinValue &&
                             (DateTime.Now - _lastReoff).TotalSeconds < 15 && _reoffCount > 0)
                    {
                        _pauseUntil = DateTime.Now.AddSeconds(PauseSeconds);
                        lit = false;
                        Log.Write("刚压回又被点亮，判定有人在操作，暂停自动熄屏 " + PauseSeconds + " 秒");
                    }
                    else if (!ScreenController.TestIgnoreInput &&
                             ScreenController.LastInputAge.TotalSeconds < 45)
                    {
                        // 最近还有人在动键鼠，先别抢屏幕
                        _pauseUntil = DateTime.Now.AddSeconds(PauseSeconds);
                        lit = false;
                        Log.Write("近 45 秒内还有键鼠操作，继续暂停自动熄屏 " + PauseSeconds + " 秒");
                    }
                    else
                    {
                        _reoffCount++;
                        Log.Write("屏幕被点亮且无键鼠输入，自动重新熄屏（第 " + _reoffCount + " 次）");
                        try { ScreenController.TurnOff(cfg); }
                        catch (Exception ex) { Log.Write("重新熄屏失败：" + ex.Message); }

                        _lastReoff = DateTime.Now;
                        Thread.Sleep(900);
                        lit = false;
                        graceEnd = DateTime.MaxValue;

                        if (_reoffCount >= MaxReoff)
                        {
                            Log.Write("已连续压回 " + MaxReoff + " 次，停止守护以免与程序打架");
                            return;
                        }
                    }
                }

                Thread.Sleep(400);
            }
        }
    }
}
