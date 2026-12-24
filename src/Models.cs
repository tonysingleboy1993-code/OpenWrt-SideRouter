using System;
using System.Collections.Generic;

namespace OpenWrtSideRouter
{
    public enum GatewayState
    {
        Unknown,
        Preview,
        NotProvisioned,
        VmStopped,
        Standby,
        Active,
        Mismatch
    }

    public sealed class SubnetPlan
    {
        public string Prefix { get; set; }
        public string ModemGateway { get; set; }
        public string OpenWrtIp { get; set; }
        public string WindowsIp { get; set; }
        public string Netmask { get; set; }
        public int PrefixLength { get; set; }

        public SubnetPlan()
        {
            Prefix = "192.168.1";
            ModemGateway = "192.168.1.1";
            OpenWrtIp = "192.168.1.50";
            WindowsIp = "192.168.1.51";
            Netmask = "255.255.255.0";
            PrefixLength = 24;
        }

        public override string ToString()
        {
            return string.Format(
                "Modem={0} | OpenWrt={1} | Windows={2}/{3}",
                ModemGateway,
                OpenWrtIp,
                WindowsIp,
                PrefixLength);
        }
    }

    public sealed class GatewaySnapshot
    {
        public GatewayState State { get; set; }
        public string StatusLabel { get; set; }
        public string AdapterName { get; set; }
        public string AdapterDescription { get; set; }
        public string WindowsIp { get; set; }
        public string ActiveGateway { get; set; }
        public string ModemGateway { get; set; }
        public string OpenWrtIp { get; set; }
        public string DnsServers { get; set; }
        public int Mtu { get; set; }
        public bool DhcpEnabled { get; set; }
        public bool Ipv6Enabled { get; set; }
        public bool SwitchExists { get; set; }
        public bool VmExists { get; set; }
        public string VmState { get; set; }
        public bool SerialPipeAvailable { get; set; }
        public bool OpenWrtReachable { get; set; }
        public string LastChecked { get; set; }
        public string Note { get; set; }
        public SubnetPlan Plan { get; set; }

        public GatewaySnapshot()
        {
            State = GatewayState.Unknown;
            StatusLabel = "CHECKING";
            AdapterName = "(detecting)";
            AdapterDescription = "";
            WindowsIp = "-";
            ActiveGateway = "-";
            ModemGateway = "-";
            OpenWrtIp = "-";
            DnsServers = "-";
            Mtu = 1500;
            DhcpEnabled = true;
            Ipv6Enabled = true;
            VmState = "Unknown";
            LastChecked = DateTime.Now.ToString("HH:mm:ss");
            Note = "";
            Plan = new SubnetPlan();
        }
    }

    public sealed class CommandResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }
        public bool TimedOut { get; set; }

        public CommandResult()
        {
            StdOut = "";
            StdErr = "";
        }

        public bool Succeeded
        {
            get { return !TimedOut && ExitCode == 0; }
        }
    }

    public sealed class PhysicalNicInfo
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Status { get; set; }
        public string LinkSpeed { get; set; }

        public PhysicalNicInfo()
        {
            Name = "";
            Description = "";
            Status = "";
            LinkSpeed = "";
        }

        public override string ToString()
        {
            if (string.IsNullOrEmpty(LinkSpeed))
            {
                return string.Format("{0} - {1} ({2})", Name, Description, Status);
            }
            return string.Format("{0} - {1} ({2}, {3})", Name, Description, Status, LinkSpeed);
        }
    }

    public sealed class SelfTestReport
    {
        public List<string> Lines { get; private set; }
        public int Passed { get; set; }
        public int Failed { get; set; }

        public SelfTestReport()
        {
            Lines = new List<string>();
        }

        public void Pass(string name, string detail)
        {
            Passed++;
            Lines.Add(string.Format("[PASS] {0}: {1}", name, detail));
        }

        public void Fail(string name, string detail)
        {
            Failed++;
            Lines.Add(string.Format("[FAIL] {0}: {1}", name, detail));
        }
    }
}
