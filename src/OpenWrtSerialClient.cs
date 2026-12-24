using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OpenWrtSideRouter
{
    public sealed class OpenWrtSerialClient
    {
        public const string DefaultPipeName = "openwrt_console";
        public const string DefaultPipePath = @"\\.\pipe\openwrt_console";

        private static readonly Regex PromptRegex = new Regex(
            @"root@[^\r\n:#]+:(?:~|/)[#\$]\s*$|root@OpenWrt[^\r\n]*#\s*$",
            RegexOptions.Multiline);

        private static readonly Regex AnsiRegex = new Regex(
            @"\x1B\[[0-9;?]*[ -/]*[@-~]",
            RegexOptions.Compiled);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PeekNamedPipe(
            SafePipeHandle hNamedPipe,
            byte[] lpBuffer,
            uint nBufferSize,
            out uint lpBytesRead,
            out uint lpTotalBytesAvail,
            out uint lpBytesLeftThisMessage);

        private readonly string _pipeName;
        private readonly Action<string> _log;

        public OpenWrtSerialClient(string pipeName, Action<string> log)
        {
            _pipeName = string.IsNullOrEmpty(pipeName) ? DefaultPipeName : pipeName;
            _log = log;
        }

        public static bool IsPipePresent(string pipeName)
        {
            string target = string.IsNullOrEmpty(pipeName) ? DefaultPipeName : pipeName;
            try
            {
                string[] pipes = Directory.GetFiles(@"\\.\pipe\");
                for (int i = 0; i < pipes.Length; i++)
                {
                    if (string.Equals(pipes[i], @"\\.\pipe\" + target, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore enumeration errors on restricted environments.
            }
            return false;
        }

        public static string BuildSyncScript(SubnetPlan plan)
        {
            if (plan == null)
            {
                throw new ArgumentNullException("plan");
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("uci set network.lan.proto='static'\n");
            sb.AppendFormat("uci set network.lan.ipaddr='{0}'\n", plan.OpenWrtIp);
            sb.AppendFormat("uci set network.lan.netmask='{0}'\n", plan.Netmask);
            sb.AppendFormat("uci set network.lan.gateway='{0}'\n", plan.ModemGateway);
            sb.Append("uci -q delete network.lan.dns\n");
            sb.AppendFormat("uci add_list network.lan.dns='{0}'\n", plan.ModemGateway);
            sb.Append("uci add_list network.lan.dns='1.1.1.1'\n");
            sb.Append("uci set dhcp.lan.ignore='1'\n");
            sb.Append("uci set dhcp.lan.dhcpv6='disabled'\n");
            sb.Append("uci set dhcp.lan.ra='disabled'\n");
            sb.Append("LAN_IDX=''\n");
            sb.Append("i=0\n");
            sb.Append("while uci -q get firewall.@zone[$i] >/dev/null 2>&1; do\n");
            sb.Append("  zname=$(uci -q get firewall.@zone[$i].name)\n");
            sb.Append("  if [ \"$zname\" = \"lan\" ]; then LAN_IDX=$i; break; fi\n");
            sb.Append("  i=$((i+1))\n");
            sb.Append("done\n");
            sb.Append("if [ -n \"$LAN_IDX\" ]; then\n");
            sb.Append("  uci set firewall.@zone[$LAN_IDX].masq='1'\n");
            sb.Append("  uci set firewall.@zone[$LAN_IDX].mtu_fix='1'\n");
            sb.Append("  uci set firewall.@zone[$LAN_IDX].forward='ACCEPT'\n");
            sb.Append("fi\n");
            sb.Append("uci commit network\n");
            sb.Append("uci commit dhcp\n");
            sb.Append("uci commit firewall\n");
            sb.Append("touch /etc/sysctl.conf\n");
            sb.Append("set_sysctl() {\n");
            sb.Append("  key=\"$1\"; val=\"$2\"\n");
            sb.Append("  if grep -qE \"^[#[:space:]]*${key}=\" /etc/sysctl.conf; then\n");
            sb.Append("    sed -i \"s|^[#[:space:]]*${key}=.*|${key}=${val}|\" /etc/sysctl.conf\n");
            sb.Append("  else\n");
            sb.Append("    printf '%s=%s\\n' \"$key\" \"$val\" >> /etc/sysctl.conf\n");
            sb.Append("  fi\n");
            sb.Append("}\n");
            sb.Append("set_sysctl net.ipv4.conf.all.send_redirects 0\n");
            sb.Append("set_sysctl net.ipv4.conf.default.send_redirects 0\n");
            sb.Append("set_sysctl net.ipv4.conf.br-lan.send_redirects 0\n");
            sb.Append("set_sysctl net.netfilter.nf_conntrack_tcp_timeout_established 7200\n");
            sb.Append("set_sysctl net.netfilter.nf_conntrack_udp_timeout 60\n");
            sb.Append("set_sysctl net.netfilter.nf_conntrack_udp_timeout_stream 180\n");
            sb.Append("set_sysctl net.ipv4.tcp_keepalive_time 60\n");
            sb.Append("set_sysctl net.ipv4.tcp_keepalive_intvl 10\n");
            sb.Append("set_sysctl net.ipv4.tcp_keepalive_probes 6\n");
            sb.Append("set_sysctl net.ipv4.tcp_mtu_probing 1\n");
            sb.Append("sysctl -p >/dev/null 2>&1 || true\n");
            sb.Append("/etc/init.d/dnsmasq restart >/dev/null 2>&1 || true\n");
            sb.Append("/etc/init.d/firewall restart >/dev/null 2>&1 || true\n");
            sb.Append("/etc/init.d/network restart >/dev/null 2>&1 || true\n");
            sb.Append("sleep 2\n");
            sb.Append("uci -q get network.lan.ipaddr\n");
            sb.Append("uci -q get network.lan.gateway\n");
            sb.Append("uci -q get dhcp.lan.ignore\n");
            return sb.ToString();
        }

        public string ProbeGatewayOverPipe(int timeoutMs)
        {
            using (NamedPipeClientStream pipe = Connect(timeoutMs))
            {
                if (pipe == null)
                {
                    return null;
                }

                if (!WaitForPrompt(pipe, 10000))
                {
                    return null;
                }

                string cmd = "GW=''; "
                    + "if command -v udhcpc >/dev/null 2>&1; then "
                    + "OUT=$(udhcpc -i br-lan -q -n -t 2 -T 2 -s /bin/sh -O router 2>&1 || true); "
                    + "GW=$(echo \"$OUT\" | grep -oE '([0-9]{1,3}\\.){3}[0-9]{1,3}' | head -n 1); "
                    + "fi; "
                    + "if [ -z \"$GW\" ]; then GW=$(uci -q get network.lan.gateway); fi; "
                    + "echo \"PROBE_GW=$GW\"";

                string output = RunCommand(pipe, cmd, 15000);
                Match m = Regex.Match(output, @"PROBE_GW=([0-9]{1,3}(?:\.[0-9]{1,3}){3})");
                if (m.Success)
                {
                    string gw = m.Groups[1].Value;
                    if (NetworkEngine.TestValidIpv4(gw))
                    {
                        return gw;
                    }
                }
            }
            return null;
        }

        public bool SyncOpenWrtConfig(SubnetPlan plan, int timeoutMs, out string detail)
        {
            detail = "";
            if (plan == null)
            {
                detail = "Subnet plan is missing.";
                return false;
            }

            try
            {
                using (NamedPipeClientStream pipe = Connect(timeoutMs))
                {
                    if (pipe == null)
                    {
                        detail = string.Format("Could not connect to serial pipe \\\\.\\pipe\\{0}.", _pipeName);
                        return false;
                    }

                    Log("Connected to OpenWrt COM1 serial pipe. Waiting for shell prompt...");
                    if (!WaitForPrompt(pipe, Math.Max(15000, timeoutMs)))
                    {
                        detail = "OpenWrt shell prompt did not respond on COM1 serial console.";
                        return false;
                    }

                    // Write script via base64 chunks to avoid serial line-wrapping corruption.
                    string scriptText = BuildSyncScript(plan);
                    string b64 = Convert.ToBase64String(Encoding.ASCII.GetBytes(scriptText));

                    // Fallback: pure POSIX sh write in chunks when base64 is absent on minimal OpenWrt.
                    string testB64 = RunCommand(pipe, "command -v base64 >/dev/null 2>&1 && echo HAS_B64 || echo NO_B64", 8000);
                    if (testB64.Contains("HAS_B64"))
                    {
                        int chunkSize = 180;
                        RunCommand(pipe, ": > /tmp/sr_sync.b64", 5000);
                        for (int offset = 0; offset < b64.Length; offset += chunkSize)
                        {
                            int len = Math.Min(chunkSize, b64.Length - offset);
                            string chunk = b64.Substring(offset, len);
                            RunCommand(pipe, string.Format("printf '%s' '{0}' >> /tmp/sr_sync.b64", chunk), 5000);
                        }
                        RunCommand(pipe, "base64 -d /tmp/sr_sync.b64 > /tmp/sr_sync.sh && rm -f /tmp/sr_sync.b64", 8000);
                    }
                    else
                    {
                        string[] lines = scriptText.Split('\n');
                        RunCommand(pipe, ": > /tmp/sr_sync.sh", 5000);
                        for (int i = 0; i < lines.Length; i++)
                        {
                            string line = lines[i].TrimEnd('\r');
                            if (line.Length == 0)
                            {
                                continue;
                            }
                            string escaped = line.Replace("'", "'\\''");
                            RunCommand(pipe, string.Format("printf '%s\\n' '{0}' >> /tmp/sr_sync.sh", escaped), 5000);
                        }
                    }

                    Log(string.Format("Applying vanilla OpenWrt config ({0})...", plan.ToString()));
                    string result = RunCommand(pipe, "sh /tmp/sr_sync.sh && rm -f /tmp/sr_sync.sh", 35000);
                    if (result.Contains(plan.OpenWrtIp) && result.Contains(plan.ModemGateway))
                    {
                        detail = string.Format("OpenWrt synced: LAN={0}, Gateway={1}, DHCP=off, Firewall=masquerade+MSS-clamp, Sysctl=tuned.",
                            plan.OpenWrtIp, plan.ModemGateway);
                        return true;
                    }

                    // Double-check via direct UCI query in case network restart delayed stdout.
                    string check = RunCommand(pipe, "uci -q get network.lan.ipaddr; uci -q get network.lan.gateway", 10000);
                    if (check.Contains(plan.OpenWrtIp) && check.Contains(plan.ModemGateway))
                    {
                        detail = string.Format("OpenWrt synced: LAN={0}, Gateway={1}.", plan.OpenWrtIp, plan.ModemGateway);
                        return true;
                    }

                    detail = "OpenWrt sync finished but verification output did not match expected IP/gateway.";
                    return false;
                }
            }
            catch (Exception ex)
            {
                detail = "Serial console error: " + ex.Message;
                return false;
            }
        }

        private NamedPipeClientStream Connect(int timeoutMs)
        {
            try
            {
                NamedPipeClientStream pipe = new NamedPipeClientStream(
                    ".",
                    _pipeName,
                    PipeDirection.InOut,
                    PipeOptions.None);
                pipe.Connect(timeoutMs);
                return pipe;
            }
            catch
            {
                return null;
            }
        }

        private bool WaitForPrompt(NamedPipeClientStream pipe, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            StringBuilder buffer = new StringBuilder();
            DateTime nextEnter = DateTime.UtcNow;

            while (DateTime.UtcNow < deadline)
            {
                if (DateTime.UtcNow >= nextEnter)
                {
                    WriteRaw(pipe, "\n");
                    nextEnter = DateTime.UtcNow.AddMilliseconds(1800);
                }

                string chunk = ReadAvailable(pipe, 400);
                if (chunk.Length > 0)
                {
                    buffer.Append(StripAnsi(chunk));
                    if (PromptRegex.IsMatch(buffer.ToString()))
                    {
                        return true;
                    }
                    if (buffer.Length > 8192)
                    {
                        buffer.Remove(0, buffer.Length - 4096);
                    }
                }
            }
            return false;
        }

        private string RunCommand(NamedPipeClientStream pipe, string command, int timeoutMs)
        {
            // Drain any stale console output before issuing command.
            ReadAvailable(pipe, 150);

            string marker = string.Format("__DONE_{0}__", DateTime.UtcNow.Ticks);
            string lineRegexPattern = string.Format(@"(?m)^{0}:(\d+)\r?$", Regex.Escape(marker));
            Regex doneRegex = new Regex(lineRegexPattern);

            string payload = string.Format("{0}\nprintf '\\n{1}:%s\\n' \"$?\"\n", command, marker);
            WriteRaw(pipe, payload);

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            StringBuilder output = new StringBuilder();

            while (DateTime.UtcNow < deadline)
            {
                string chunk = ReadAvailable(pipe, 250);
                if (chunk.Length > 0)
                {
                    output.Append(StripAnsi(chunk));
                    if (doneRegex.IsMatch(output.ToString()))
                    {
                        break;
                    }
                }
            }

            return output.ToString();
        }

        private static void WriteRaw(NamedPipeClientStream pipe, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
        }

        private static string ReadAvailable(NamedPipeClientStream pipe, int waitMs)
        {
            StringBuilder sb = new StringBuilder();
            DateTime end = DateTime.UtcNow.AddMilliseconds(waitMs);
            byte[] buf = new byte[4096];

            while (DateTime.UtcNow < end)
            {
                uint bytesRead;
                uint avail;
                uint left;
                bool ok = PeekNamedPipe(pipe.SafePipeHandle, null, 0, out bytesRead, out avail, out left);
                if (!ok)
                {
                    break;
                }
                if (avail > 0)
                {
                    int toRead = (int)Math.Min(avail, (uint)buf.Length);
                    int n = pipe.Read(buf, 0, toRead);
                    if (n > 0)
                    {
                        sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                        continue;
                    }
                }
                Thread.Sleep(40);
            }
            return sb.ToString();
        }

        private static string StripAnsi(string text)
        {
            return AnsiRegex.Replace(text, "");
        }

        private void Log(string msg)
        {
            if (_log != null)
            {
                _log(msg);
            }
        }
    }
}
