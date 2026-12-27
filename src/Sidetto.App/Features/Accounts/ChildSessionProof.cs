/*
 * 文件职责：助手、主程序、输入代理和独立登录代理共用本机一位会话判定协议。
 * 限制：同时编入 .NET Framework 登录代理，不依赖主程序、界面或启动项编辑器。
 */
#nullable disable
using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Sidetto.SessionIdentity
{
    internal static class ChildSessionProof
    {
        internal const string Registration = @"SOFTWARE\Sidetto\SessionAccounts";
        internal const int Limit = 2;

        /// <summary>普通权限的助手判定使用独立名称，不得用于登录时跳过应用。</summary>
        internal static string Channel(string sid, bool assistantOnly) =>
            "Sidetto.Startup.Independent." + sid + (assistantOnly ? ".Assistant" : "");

        /// <summary>读取管理员维护的 SID、用户名对，拒绝不完整、重名、自指或有歧义的登记。</summary>
        internal static bool ValidPairs(string owner, string[] pairs)
        {
            if (string.IsNullOrWhiteSpace(owner) || pairs == null ||
                pairs.Length == 0 || pairs.Length > Limit * 2 || pairs.Length % 2 != 0) return false;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { owner };
            for (int i = 0; i < pairs.Length; i += 2)
            {
                if (string.IsNullOrWhiteSpace(pairs[i]) || string.IsNullOrWhiteSpace(pairs[i + 1]) ||
                    !ids.Add(pairs[i]) || !names.Add(pairs[i + 1])) return false;
            }
            return true;
        }

        /// <summary>只比较登记的 SID，不能把另一个用户的名称误认成目标身份。</summary>
        internal static bool Registered(string owner, string sid, string[] pairs)
        {
            if (!ValidPairs(owner, pairs)) return false;
            for (int i = 0; i < pairs.Length; i += 2)
                if (pairs[i] == sid) return true;
            return false;
        }

        /// <summary>先核对主桌面是否登记了当前 SID，再接受主桌面给出的会话判定。无主窗口时正常登录。</summary>
        internal static bool IsIndependent(bool assistantOnly, uint expectedServer = 0)
        {
            try
            {
                using (var current = WindowsIdentity.GetCurrent())
                using (var key = Registry.LocalMachine.OpenSubKey(Registration))
                {
                    if (key == null || current.User == null) return false;
                    string sid = current.User.Value;
                    // 登录后多个代理可能同时排队核验，给它们留出等待时间；不延长登录时启动项的等待。
                    return Ask(Channel(sid, assistantOnly), owner => Registered(owner, sid, key.GetValue(owner) as string[]),
                        timeout: expectedServer != 0 ? 2500 : 100,
                        expectedServer: expectedServer);
                }
            }
            catch (Exception) { return false; }
        }

        /// <summary>只读本机管道，核验 Windows 返回的所有者。无回应、读取故障或会话不匹配都不视为子会话。</summary>
        internal static bool Ask(string name, Func<string, bool> registered, int timeout = 100, uint expectedServer = 0)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.In,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(timeout);
                    // 代理数据与判定分开传输，要求两条管道都由同一个主程序提供。
                    if (expectedServer != 0 && (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server)
                        || server != expectedServer)) return false;
                    var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
                    if (owner == null || !registered(owner.Value)) return false;
                    byte[] decision = new byte[1];
                    var pending = pipe.ReadAsync(decision, 0, 1);
                    return pending.Wait(1200) && pending.Result == 1 && decision[0] == 1;
                }
            }
            catch (Exception) { return false; }
        }

        /// <summary>只信任 Windows 返回的服务端进程编号，不能用管道名判断归属。</summary>
        [DllImport("kernel32.dll")]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint server);
    }
}
