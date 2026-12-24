using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace OpenWrtSideRouter
{
    public static class NetworkEngine
    {
        public const string SwitchName = "OpenWrt-External";
        public const string VmName = "OpenWrt-Gateway";
        public const string PreferredAdapterName = "vEthernet (OpenWrt-External)";

        public static bool TestValidIpv4(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip))
            {
                return false;
            }
            IPAddress parsed;
            if (!IPAddress.TryParse(ip.Trim(), out parsed))
            {
                return false;
            }
            if (parsed.AddressFamily != AddressFamily.InterNetwork)
            {
                return false;
            }
            string[] parts = ip.Trim().Split('.');
            return parts.Length == 4;
        }

        public static SubnetPlan ComputeSubnetPlan(string modemGateway)
        {
            string gw = TestValidIpv4(modemGateway) ? modemGateway.Trim() : "192.168.1.1";
            string[] parts = gw.Split('.');
            string prefix = string.Format("{0}.{1}.{2}", parts[0], parts[1], parts[2]);
            int gwLast;
            if (!int.TryParse(parts[3], out gwLast))
            {
                gwLast = 1;
            }

            // Avoid colliding with modem IP when modem uses .50 or .51.
            int owrtLast = (gwLast == 50) ? 52 : 50;
            int winLast = (gwLast == 51) ? 53 : 51;
            if (winLast == owrtLast)
            {
                winLast = owrtLast + 1;
            }

            SubnetPlan plan = new SubnetPlan();
            plan.Prefix = prefix;
            plan.ModemGateway = gw;
            plan.OpenWrtIp = string.Format("{0}.{1}", prefix, owrtLast);
            plan.WindowsIp = string.Format("{0}.{1}", prefix, winLast);
            plan.Netmask = "255.255.255.0";
            plan.PrefixLength = 24;
            return plan;
        }

        public static bool IsElevated()
        {
            try
            {
                System.Security.Principal.WindowsIdentity id =
                    System.Security.Principal.WindowsIdentity.GetCurrent();
                System.Security.Principal.WindowsPrincipal p =
                    new System.Security.Principal.WindowsPrincipal(id);
                return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static CommandResult RunHiddenProcess(string fileName, string arguments, int timeoutMs)
        {
            CommandResult result = new CommandResult();
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = arguments;
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            StringBuilder stdout = new StringBuilder();
            StringBuilder stderr = new StringBuilder();

            using (Process proc = new Process())
            {
                proc.StartInfo = psi;
                proc.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null)
                    {
                        stdout.AppendLine(e.Data);
                    }
                };
                proc.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null)
                    {
                        stderr.AppendLine(e.Data);
                    }
                };

                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                if (timeoutMs <= 0)
                {
                    proc.WaitForExit();
                }
                else
                {
                    bool exited = proc.WaitForExit(timeoutMs);
                    if (!exited)
                    {
                        result.TimedOut = true;
                        try
                        {
                            proc.Kill();
                        }
                        catch
                        {
                            // Process already exited.
                        }
                    }
                }

                // Wait briefly for async readers to flush.
                try { proc.WaitForExit(500); } catch { }

                result.ExitCode = result.TimedOut ? -1 : proc.ExitCode;
                result.StdOut = stdout.ToString().Trim();
                result.StdErr = stderr.ToString().Trim();
            }

            return result;
        }

        public static CommandResult RunPowerShell(string script, int timeoutMs)
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            string args = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded;
            return RunHiddenProcess("powershell.exe", args, timeoutMs);
        }

        public static string EscapePsSingle(string value)
        {
            if (value == null)
            {
                return "";
            }
            return value.Replace("'", "''");
        }

        public static bool PingHost(string host, int timeoutMs)
        {
            if (!TestValidIpv4(host))
            {
                return false;
            }
            try
            {
                using (Ping ping = new Ping())
                {
                    PingReply reply = ping.Send(host, timeoutMs);
                    return reply != null && reply.Status == IPStatus.Success;
                }
            }
            catch
            {
                return false;
            }
        }

        public static GatewaySnapshot InspectLiveStatus(bool previewMode)
        {
            GatewaySnapshot snap = new GatewaySnapshot();
            snap.LastChecked = DateTime.Now.ToString("HH:mm:ss");

            if (previewMode)
            {
                SubnetPlan demoPlan = ComputeSubnetPlan("192.168.1.1");
                snap.State = GatewayState.Preview;
                snap.StatusLabel = "PREVIEW";
                snap.AdapterName = PreferredAdapterName;
                snap.AdapterDescription = "Hyper-V Virtual Ethernet Adapter";
                snap.WindowsIp = demoPlan.WindowsIp;
                snap.ActiveGateway = demoPlan.OpenWrtIp;
                snap.ModemGateway = demoPlan.ModemGateway;
                snap.OpenWrtIp = demoPlan.OpenWrtIp;
                snap.DnsServers = "1.1.1.1, 8.8.8.8";
                snap.Mtu = 1500;
                snap.DhcpEnabled = false;
                snap.Ipv6Enabled = false;
                snap.SwitchExists = true;
                snap.VmExists = true;
                snap.VmState = "Running";
                snap.SerialPipeAvailable = true;
                snap.OpenWrtReachable = true;
                snap.Plan = demoPlan;
                snap.Note = "Preview mode: displaying simulated side-router topology without modifying any network settings.";
                return snap;
            }

            // Read-only .NET NetworkInterface discovery (works cleanly even non-elevated).
            NetworkInterface targetNic = FindPreferredUnderlayNic();
            if (targetNic != null)
            {
                snap.AdapterName = targetNic.Name;
                snap.AdapterDescription = targetNic.Description;
                IPInterfaceProperties props = targetNic.GetIPProperties();
                IPv4InterfaceProperties v4 = null;
                try { v4 = props.GetIPv4Properties(); } catch { }
                if (v4 != null)
                {
                    snap.Mtu = v4.Mtu;
                    snap.DhcpEnabled = v4.IsDhcpEnabled;
                }

                for (int i = 0; i < props.UnicastAddresses.Count; i++)
                {
                    UnicastIPAddressInformation u = props.UnicastAddresses[i];
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        snap.WindowsIp = u.Address.ToString();
                        break;
                    }
                }

                for (int i = 0; i < props.GatewayAddresses.Count; i++)
                {
                    GatewayIPAddressInformation g = props.GatewayAddresses[i];
                    if (g.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        snap.ActiveGateway = g.Address.ToString();
                        break;
                    }
                }

                List<string> dnsList = new List<string>();
                for (int i = 0; i < props.DnsAddresses.Count; i++)
                {
                    IPAddress d = props.DnsAddresses[i];
                    if (d.AddressFamily == AddressFamily.InterNetwork)
                    {
                        dnsList.Add(d.ToString());
                    }
                }
                if (dnsList.Count > 0)
                {
                    snap.DnsServers = string.Join(", ", dnsList.ToArray());
                }

                snap.Ipv6Enabled = targetNic.Supports(NetworkInterfaceComponent.IPv6);
                snap.SwitchExists = string.Equals(targetNic.Name, PreferredAdapterName, StringComparison.OrdinalIgnoreCase);
            }

            snap.SerialPipeAvailable = OpenWrtSerialClient.IsPipePresent(OpenWrtSerialClient.DefaultPipeName);

            // Check Hyper-V VM status only when elevated to avoid permission noise in read-only runs.
            if (IsElevated())
            {
                string hvScript =
                    "$sw = Get-VMSwitch -Name '" + EscapePsSingle(SwitchName) + "' -ErrorAction SilentlyContinue; "
                    + "$vm = Get-VM -Name '" + EscapePsSingle(VmName) + "' -ErrorAction SilentlyContinue; "
                    + "$swFlag = if ($sw) { '1' } else { '0' }; "
                    + "$vmFlag = if ($vm) { '1' } else { '0' }; "
                    + "$vmState = if ($vm) { [string]$vm.State } else { 'Missing' }; "
                    + "Write-Output (\"SW=$swFlag|VM=$vmFlag|STATE=$vmState\")";
                CommandResult hv = RunPowerShell(hvScript, 10000);
                if (hv.Succeeded && hv.StdOut.Contains("SW="))
                {
                    snap.SwitchExists = hv.StdOut.Contains("SW=1");
                    snap.VmExists = hv.StdOut.Contains("VM=1");
                    Match m = Regex.Match(hv.StdOut, @"STATE=([A-Za-z]+)");
                    if (m.Success)
                    {
                        snap.VmState = m.Groups[1].Value;
                    }
                }
            }
            else if (snap.SwitchExists || snap.SerialPipeAvailable)
            {
                snap.VmExists = snap.SerialPipeAvailable;
                snap.VmState = snap.SerialPipeAvailable ? "Running (pipe detected)" : "Requires Admin";
            }

            // Compute modem subnet plan safely from active gateway (or fallback to IP prefix).
            string detectedModem = null;
            if (TestValidIpv4(snap.ActiveGateway) && !IsSideRouterIp(snap.ActiveGateway))
            {
                detectedModem = snap.ActiveGateway;
            }
            else if (TestValidIpv4(snap.WindowsIp))
            {
                string[] parts = snap.WindowsIp.Split('.');
                detectedModem = string.Format("{0}.{1}.{2}.1", parts[0], parts[1], parts[2]);
            }

            SubnetPlan plan = ComputeSubnetPlan(detectedModem ?? "192.168.1.1");
            snap.Plan = plan;
            snap.ModemGateway = plan.ModemGateway;
            snap.OpenWrtIp = plan.OpenWrtIp;

            bool isPointingToSideRouter = TestValidIpv4(snap.ActiveGateway) && IsSideRouterIp(snap.ActiveGateway);
            if (isPointingToSideRouter)
            {
                snap.OpenWrtIp = snap.ActiveGateway;
                snap.OpenWrtReachable = PingHost(snap.ActiveGateway, 600);
            }
            else
            {
                snap.OpenWrtReachable = PingHost(plan.OpenWrtIp, 400);
            }

            if (isPointingToSideRouter && snap.OpenWrtReachable)
            {
                snap.State = GatewayState.Active;
                snap.StatusLabel = "ACTIVE";
                snap.Note = "Traffic is transparently routed through the OpenWrt side-router VM.";
            }
            else if (isPointingToSideRouter && !snap.OpenWrtReachable)
            {
                snap.State = GatewayState.Mismatch;
                snap.StatusLabel = "MISMATCH";
                snap.Note = "Gateway points to a side-router IP that is not responding. Click Enable to resync or Disable to restore DHCP.";
            }
            else if (!snap.SwitchExists && IsElevated() && !snap.VmExists)
            {
                snap.State = GatewayState.NotProvisioned;
                snap.StatusLabel = "NOT PROVISIONED";
                snap.Note = "Hyper-V External vSwitch and OpenWrt VM are not provisioned yet. Click Setup / Provision VM.";
            }
            else if (IsElevated() && snap.VmExists && !string.Equals(snap.VmState, "Running", StringComparison.OrdinalIgnoreCase))
            {
                snap.State = GatewayState.VmStopped;
                snap.StatusLabel = "VM STOPPED";
                snap.Note = "OpenWrt VM exists but is stopped. Click Enable Side-Router to start and connect.";
            }
            else
            {
                snap.State = GatewayState.Standby;
                snap.StatusLabel = "STANDBY";
                snap.Note = string.Format("Direct DHCP mode on {0}. Ready to route via {1}.", plan.ModemGateway, plan.OpenWrtIp);
            }

            return snap;
        }

        private static bool IsSideRouterIp(string ip)
        {
            if (!TestValidIpv4(ip))
            {
                return false;
            }
            return ip.EndsWith(".50", StringComparison.Ordinal) || ip.EndsWith(".52", StringComparison.Ordinal);
        }

        private static NetworkInterface FindPreferredUnderlayNic()
        {
            NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
            NetworkInterface ethernetFallback = null;
            NetworkInterface activeLanFallback = null;

            for (int i = 0; i < all.Length; i++)
            {
                NetworkInterface nic = all[i];
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }
                if (string.Equals(nic.Name, PreferredAdapterName, StringComparison.OrdinalIgnoreCase))
                {
                    return nic;
                }
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }
                if (string.Equals(nic.Name, "Ethernet", StringComparison.OrdinalIgnoreCase))
                {
                    ethernetFallback = nic;
                }
                if (activeLanFallback == null &&
                    !nic.Name.StartsWith("vEthernet (Default Switch)", StringComparison.OrdinalIgnoreCase) &&
                    !nic.Name.StartsWith("vEthernet (WSL", StringComparison.OrdinalIgnoreCase) &&
                    nic.GetIPProperties().GatewayAddresses.Count > 0)
                {
                    activeLanFallback = nic;
                }
            }

            if (ethernetFallback != null)
            {
                return ethernetFallback;
            }
            return activeLanFallback;
        }

        public static string ResolveModemGateway(string adapterName, Action<string> log)
        {
            // 1) Active gateway if not a side-router IP.
            NetworkInterface nic = FindNicByName(adapterName);
            if (nic != null)
            {
                IPInterfaceProperties props = nic.GetIPProperties();
                for (int i = 0; i < props.GatewayAddresses.Count; i++)
                {
                    IPAddress g = props.GatewayAddresses[i].Address;
                    if (g.AddressFamily == AddressFamily.InterNetwork)
                    {
                        string gw = g.ToString();
                        if (!IsSideRouterIp(gw))
                        {
                            return gw;
                        }
                    }
                }
            }

            // 2) Probe live modem gateway over OpenWrt COM1 pipe (udhcpc read-only broadcast).
            if (OpenWrtSerialClient.IsPipePresent(OpenWrtSerialClient.DefaultPipeName))
            {
                if (log != null)
                {
                    log("Probing upstream modem DHCP gateway via OpenWrt COM1 console...");
                }
                OpenWrtSerialClient serial = new OpenWrtSerialClient(OpenWrtSerialClient.DefaultPipeName, log);
                string probed = serial.ProbeGatewayOverPipe(8000);
                if (TestValidIpv4(probed) && !IsSideRouterIp(probed))
                {
                    return probed;
                }
            }

            // 3) Check if any IPv4 prefix already exists on adapter and assume .1.
            if (nic != null)
            {
                IPInterfaceProperties props = nic.GetIPProperties();
                for (int i = 0; i < props.UnicastAddresses.Count; i++)
                {
                    IPAddress addr = props.UnicastAddresses[i].Address;
                    if (addr.AddressFamily == AddressFamily.InterNetwork)
                    {
                        string[] parts = addr.ToString().Split('.');
                        if (parts.Length == 4)
                        {
                            string candidate = string.Format("{0}.{1}.{2}.1", parts[0], parts[1], parts[2]);
                            if (PingHost(candidate, 500))
                            {
                                return candidate;
                            }
                        }
                    }
                }
            }

            return "192.168.1.1";
        }

        private static NetworkInterface FindNicByName(string adapterName)
        {
            if (string.IsNullOrEmpty(adapterName))
            {
                return null;
            }
            NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
            for (int i = 0; i < all.Length; i++)
            {
                if (string.Equals(all[i].Name, adapterName, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i];
                }
            }
            return null;
        }

        public static bool CheckVirtualizationPreFlight(out string error)
        {
            error = "";
            string ps =
                "$ErrorActionPreference = 'SilentlyContinue'; "
                + "$cpu = Get-CimInstance -ClassName Win32_Processor | Select-Object -First 1; "
                + "$vt = if ($cpu) { [string]$cpu.VirtualizationFirmwareEnabled } else { 'Unknown' }; "
                + "$hv = bcdedit /enum '{current}' 2>&1 | Out-String; "
                + "$hvOff = ($hv -match 'hypervisorlaunchtype\\s+Off'); "
                + "Write-Output \"VT=$vt|HVOFF=$hvOff\"";
            CommandResult r = RunPowerShell(ps, 12000);
            if (r.StdOut.Contains("VT=False"))
            {
                error = "Hardware virtualization (Intel VT-x / AMD-V) is disabled in BIOS/UEFI. Enable it and reboot before starting the OpenWrt VM.";
                return false;
            }
            if (r.StdOut.Contains("HVOFF=True"))
            {
                error = "Windows hypervisor launch is disabled (hypervisorlaunchtype Off). Run 'bcdedit /set hypervisorlaunchtype auto' as Admin and reboot.";
                return false;
            }
            return true;
        }

        public static bool EnableSideRouter(Action<string> log, out string summary)
        {
            summary = "";
            if (!IsElevated())
            {
                summary = "Administrator privileges are required to configure Hyper-V and Windows networking.";
                return false;
            }

            string preErr;
            if (!CheckVirtualizationPreFlight(out preErr))
            {
                summary = preErr;
                return false;
            }

            // Ensure VM exists and is running.
            string vmCheckPs =
                "$vm = Get-VM -Name '" + EscapePsSingle(VmName) + "' -ErrorAction SilentlyContinue; "
                + "if (-not $vm) { Write-Output 'VM=MISSING'; exit 0 }; "
                + "if ($vm.State -ne 'Running') { Start-VM -Name '" + EscapePsSingle(VmName) + "' -ErrorAction Stop | Out-Null; Start-Sleep -Seconds 3 }; "
                + "$vm2 = Get-VM -Name '" + EscapePsSingle(VmName) + "'; "
                + "Write-Output ('VM=' + $vm2.State)";
            log("Checking Hyper-V OpenWrt VM status...");
            CommandResult vmRes = RunPowerShell(vmCheckPs, 30000);
            if (vmRes.StdOut.Contains("VM=MISSING"))
            {
                summary = "OpenWrt-Gateway VM is not provisioned yet. Click 'Setup / Provision VM' first.";
                return false;
            }
            if (!vmRes.StdOut.Contains("VM=Running"))
            {
                summary = "Could not start OpenWrt-Gateway VM. " + vmRes.StdErr;
                return false;
            }

            // Wait for COM1 serial pipe to appear (up to 35s).
            if (!OpenWrtSerialClient.IsPipePresent(OpenWrtSerialClient.DefaultPipeName))
            {
                log("Waiting for OpenWrt COM1 serial pipe...");
                DateTime deadline = DateTime.UtcNow.AddSeconds(35);
                while (DateTime.UtcNow < deadline)
                {
                    if (OpenWrtSerialClient.IsPipePresent(OpenWrtSerialClient.DefaultPipeName))
                    {
                        break;
                    }
                    Thread.Sleep(1000);
                }
            }

            NetworkInterface nic = FindPreferredUnderlayNic();
            if (nic == null)
            {
                summary = "No active underlay Ethernet / Hyper-V external adapter found.";
                return false;
            }
            string adapterName = nic.Name;
            log("Selected underlay adapter: " + adapterName);

            string modemGw = ResolveModemGateway(adapterName, log);
            SubnetPlan plan = ComputeSubnetPlan(modemGw);
            log("Computed subnet plan: " + plan.ToString());

            // Sync vanilla OpenWrt configuration over COM1 serial pipe.
            OpenWrtSerialClient serial = new OpenWrtSerialClient(OpenWrtSerialClient.DefaultPipeName, log);
            string syncDetail;
            bool synced = serial.SyncOpenWrtConfig(plan, 20000, out syncDetail);
            if (!synced)
            {
                log("Warning: " + syncDetail);
                if (!PingHost(plan.OpenWrtIp, 1200))
                {
                    summary = "Failed to sync OpenWrt over COM1 and OpenWrt IP is unreachable: " + syncDetail;
                    return false;
                }
            }
            else
            {
                log(syncDetail);
            }

            // Configure Windows underlay adapter idempotently (MTU 1500, TCP autotuning normal, safe NRPT guard).
            string escAdapter = EscapePsSingle(adapterName);
            string winPs =
                "$ErrorActionPreference = 'Stop'\n"
                + "$name = '" + escAdapter + "'\n"
                + "$rules = Get-DnsClientNrptRule -ErrorAction SilentlyContinue\n"
                + "if ($rules) { $rules | Remove-DnsClientNrptRule -Force -ErrorAction SilentlyContinue }\n"
                + "Disable-NetAdapterBinding -Name $name -ComponentID 'ms_tcpip6' -ErrorAction SilentlyContinue | Out-Null\n"
                + "$lso = Get-NetAdapterLso -Name $name -ErrorAction SilentlyContinue\n"
                + "if ($lso -and ($lso.IPv4Enabled -or $lso.IPv6Enabled)) { Disable-NetAdapterLso -Name $name -IPv4 -IPv6 -ErrorAction SilentlyContinue | Out-Null }\n"
                + "$rsc = Get-NetAdapterRsc -Name $name -ErrorAction SilentlyContinue\n"
                + "if ($rsc -and ($rsc.IPv4Enabled -or $rsc.IPv6Enabled)) { Disable-NetAdapterRsc -Name $name -IPv4 -IPv6 -ErrorAction SilentlyContinue | Out-Null }\n"
                + "netsh int tcp set global autotuninglevel=normal | Out-Null\n"
                + "netsh interface ipv4 set subinterface \"$name\" mtu=1500 store=persistent | Out-Null\n"
                + "netsh interface ipv4 set subinterface \"$name\" mtu=1500 store=active | Out-Null\n"
                + "$curIp = (Get-NetIPAddress -InterfaceAlias $name -AddressFamily IPv4 -ErrorAction SilentlyContinue | Select-Object -First 1).IPAddress\n"
                + "$curGw = (Get-NetRoute -InterfaceAlias $name -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Select-Object -First 1).NextHop\n"
                + "if (($curIp -ne '" + plan.WindowsIp + "') -or ($curGw -ne '" + plan.OpenWrtIp + "')) {\n"
                + "  Set-NetIPInterface -InterfaceAlias $name -AddressFamily IPv4 -Dhcp Disabled -ErrorAction SilentlyContinue | Out-Null\n"
                + "  Get-NetRoute -InterfaceAlias $name -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Remove-NetRoute -Confirm:$false -ErrorAction SilentlyContinue\n"
                + "  Get-NetIPAddress -InterfaceAlias $name -AddressFamily IPv4 -ErrorAction SilentlyContinue | Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue\n"
                + "  New-NetIPAddress -InterfaceAlias $name -IPAddress '" + plan.WindowsIp + "' -PrefixLength 24 -DefaultGateway '" + plan.OpenWrtIp + "' | Out-Null\n"
                + "}\n"
                + "Set-DnsClientServerAddress -InterfaceAlias $name -ServerAddresses @('1.1.1.1','8.8.8.8') | Out-Null\n"
                + "ipconfig /flushdns | Out-Null\n"
                + "Write-Output 'WIN_OK'\n";

            log("Applying static underlay routing on " + adapterName + "...");
            CommandResult winRes = RunPowerShell(winPs, 25000);
            if (!winRes.StdOut.Contains("WIN_OK"))
            {
                summary = "Failed to configure Windows underlay adapter: " + winRes.StdErr;
                return false;
            }

            // Wait briefly and verify OpenWrt gateway responds.
            bool reachable = false;
            for (int i = 0; i < 6; i++)
            {
                if (PingHost(plan.OpenWrtIp, 1000))
                {
                    reachable = true;
                    break;
                }
                Thread.Sleep(700);
            }

            if (!reachable)
            {
                log("Warning: OpenWrt gateway ping did not answer yet; check VM console or click Refresh.");
            }
            else
            {
                log("Verified ping to OpenWrt side-router at " + plan.OpenWrtIp + ".");
            }

            summary = string.Format("Side-Router ENABLED: {0} -> OpenWrt ({1}) -> Modem ({2}).",
                plan.WindowsIp, plan.OpenWrtIp, plan.ModemGateway);
            return true;
        }

        public static bool DisableAndRestore(Action<string> log, out string summary)
        {
            summary = "";
            if (!IsElevated())
            {
                summary = "Administrator privileges are required to restore Windows network settings.";
                return false;
            }

            NetworkInterface nic = FindPreferredUnderlayNic();
            if (nic == null)
            {
                summary = "No active underlay network adapter found to restore.";
                return false;
            }

            string adapterName = nic.Name;
            string escAdapter = EscapePsSingle(adapterName);
            log("Restoring DHCP and clean defaults on " + adapterName + "...");

            string ps =
                "$ErrorActionPreference = 'Continue'\n"
                + "$name = '" + escAdapter + "'\n"
                + "$rules = Get-DnsClientNrptRule -ErrorAction SilentlyContinue\n"
                + "if ($rules) { $rules | Remove-DnsClientNrptRule -Force -ErrorAction SilentlyContinue }\n"
                + "Get-NetRoute -InterfaceAlias $name -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Where-Object { $_.NextHop -like '*.50' -or $_.NextHop -like '*.52' -or $_.Protocol -eq 'NetMgmt' } | Remove-NetRoute -Confirm:$false -ErrorAction SilentlyContinue\n"
                + "Get-NetIPAddress -InterfaceAlias $name -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.PrefixOrigin -eq 'Manual' } | Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue\n"
                + "netsh interface ipv4 set subinterface \"$name\" mtu=1500 store=persistent | Out-Null\n"
                + "netsh interface ipv4 set subinterface \"$name\" mtu=1500 store=active | Out-Null\n"
                + "Set-NetIPInterface -InterfaceAlias $name -AddressFamily IPv4 -Dhcp Enabled -AutomaticMetric Enabled | Out-Null\n"
                + "Enable-NetAdapterBinding -Name $name -ComponentID 'ms_tcpip6' -ErrorAction SilentlyContinue | Out-Null\n"
                + "Set-DnsClientServerAddress -InterfaceAlias $name -ResetServerAddresses | Out-Null\n"
                + "ipconfig /renew \"$name\" | Out-Null\n"
                + "Start-Sleep -Seconds 2\n"
                + "Set-DnsClientServerAddress -InterfaceAlias $name -ServerAddresses @('8.8.8.8','1.1.1.1') -ErrorAction SilentlyContinue | Out-Null\n"
                + "ipconfig /flushdns | Out-Null\n"
                + "$ip = (Get-NetIPAddress -InterfaceAlias $name -AddressFamily IPv4 -ErrorAction SilentlyContinue | Select-Object -First 1).IPAddress\n"
                + "$gw = (Get-NetRoute -InterfaceAlias $name -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Select-Object -First 1).NextHop\n"
                + "Write-Output (\"RESTORE_OK|IP=$ip|GW=$gw\")\n";

            CommandResult res = RunPowerShell(ps, 35000);
            if (!res.StdOut.Contains("RESTORE_OK"))
            {
                summary = "Restore encountered an error: " + res.StdErr;
                return false;
            }

            string ip = "-";
            string gw = "-";
            Match mip = Regex.Match(res.StdOut, @"IP=([0-9\.]+)");
            Match mgw = Regex.Match(res.StdOut, @"GW=([0-9\.]+)");
            if (mip.Success) { ip = mip.Groups[1].Value; }
            if (mgw.Success) { gw = mgw.Groups[1].Value; }

            summary = string.Format("Windows network restored to DHCP on {0} (IP: {1}, Gateway: {2}, DNS: 8.8.8.8 / 1.1.1.1).",
                adapterName, ip, gw);
            return true;
        }
    }
}
