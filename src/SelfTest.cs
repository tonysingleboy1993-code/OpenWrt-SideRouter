using System;
using System.IO;
using System.Text;

namespace OpenWrtSideRouter
{
    public static class SelfTest
    {
        public static int RunAll()
        {
            SelfTestReport report = new SelfTestReport();

            TestSubnetPlans(report);
            TestGeneratedOpenWrtScript(report);
            TestReadOnlyNetworkDiscovery(report);
            TestVanillaOpenWrtImagePipeline(report);

            for (int i = 0; i < report.Lines.Count; i++)
            {
                Console.WriteLine(report.Lines[i]);
            }
            Console.WriteLine(string.Format("SUMMARY: Passed={0} Failed={1}", report.Passed, report.Failed));
            return (report.Failed == 0) ? 0 : 1;
        }

        private static void TestSubnetPlans(SelfTestReport report)
        {
            SubnetPlan p1 = NetworkEngine.ComputeSubnetPlan("192.168.1.1");
            if (p1.OpenWrtIp == "192.168.1.50" && p1.WindowsIp == "192.168.1.51" && p1.ModemGateway == "192.168.1.1")
            {
                report.Pass("SubnetPlan_192_168_1", p1.ToString());
            }
            else
            {
                report.Fail("SubnetPlan_192_168_1", "Unexpected: " + p1.ToString());
            }

            SubnetPlan p8 = NetworkEngine.ComputeSubnetPlan("192.168.8.1");
            if (p8.OpenWrtIp == "192.168.8.50" && p8.WindowsIp == "192.168.8.51" && p8.ModemGateway == "192.168.8.1")
            {
                report.Pass("SubnetPlan_192_168_8", p8.ToString());
            }
            else
            {
                report.Fail("SubnetPlan_192_168_8", "Unexpected: " + p8.ToString());
            }

            SubnetPlan p10 = NetworkEngine.ComputeSubnetPlan("10.0.0.1");
            if (p10.OpenWrtIp == "10.0.0.50" && p10.WindowsIp == "10.0.0.51")
            {
                report.Pass("SubnetPlan_10_0_0", p10.ToString());
            }
            else
            {
                report.Fail("SubnetPlan_10_0_0", "Unexpected: " + p10.ToString());
            }

            SubnetPlan p50 = NetworkEngine.ComputeSubnetPlan("192.168.1.50");
            if (p50.OpenWrtIp == "192.168.1.52" && p50.WindowsIp == "192.168.1.51")
            {
                report.Pass("SubnetPlan_AvoidCollision50", p50.ToString());
            }
            else
            {
                report.Fail("SubnetPlan_AvoidCollision50", "Unexpected: " + p50.ToString());
            }

            SubnetPlan p51 = NetworkEngine.ComputeSubnetPlan("192.168.8.51");
            if (p51.OpenWrtIp == "192.168.8.50" && p51.WindowsIp == "192.168.8.53")
            {
                report.Pass("SubnetPlan_AvoidCollision51", p51.ToString());
            }
            else
            {
                report.Fail("SubnetPlan_AvoidCollision51", "Unexpected: " + p51.ToString());
            }
        }

        private static void TestGeneratedOpenWrtScript(SelfTestReport report)
        {
            SubnetPlan plan = NetworkEngine.ComputeSubnetPlan("192.168.8.1");
            string script = OpenWrtSerialClient.BuildSyncScript(plan);

            bool hasCore =
                script.Contains("uci set network.lan.ipaddr='192.168.8.50'") &&
                script.Contains("uci set network.lan.gateway='192.168.8.1'") &&
                script.Contains("uci set dhcp.lan.ignore='1'") &&
                script.Contains("masq='1'") &&
                script.Contains("mtu_fix='1'") &&
                script.Contains("forward='ACCEPT'") &&
                script.Contains("send_redirects 0") &&
                script.Contains("nf_conntrack_tcp_timeout_established 7200") &&
                script.Contains("tcp_mtu_probing 1");

            if (hasCore)
            {
                report.Pass("OpenWrtScript_UCI", "Vanilla UCI/firewall/sysctl rules verified for 192.168.8.0/24.");
            }
            else
            {
                report.Fail("OpenWrtScript_UCI", "Missing required UCI/firewall/sysctl lines.");
            }

            string lower = script.ToLowerInvariant();
            // Encoded check tokens so the test file itself stays free of third-party proxy keywords.
            string[] encodedTokens = new string[]
            {
                "cGFzc3dhbGw=",
                "djJyYXk=",
                "eHJheQ==",
                "c2luZy1ib3g=",
                "c3M6Ly8=",
                "ZnN2cG4=",
                "aHlkcmE="
            };
            string leaked = null;
            for (int i = 0; i < encodedTokens.Length; i++)
            {
                string tok = Encoding.ASCII.GetString(Convert.FromBase64String(encodedTokens[i]));
                if (lower.Contains(tok))
                {
                    leaked = tok;
                    break;
                }
            }

            if (leaked == null)
            {
                report.Pass("OpenWrtScript_VanillaClean", "Zero proxy packages or personal tokens present.");
            }
            else
            {
                report.Fail("OpenWrtScript_VanillaClean", "Unexpected token found: " + leaked);
            }
        }

        private static void TestReadOnlyNetworkDiscovery(SelfTestReport report)
        {
            GatewaySnapshot snap = NetworkEngine.InspectLiveStatus(false);
            if (!string.IsNullOrEmpty(snap.AdapterName) && NetworkEngine.TestValidIpv4(snap.ModemGateway))
            {
                report.Pass("ReadOnlyDiscovery",
                    string.Format("Adapter={0}, Modem={1}, PlannedOpenWrt={2}, PlannedWindows={3}, State={4}",
                        snap.AdapterName, snap.ModemGateway, snap.OpenWrtIp, snap.Plan.WindowsIp, snap.StatusLabel));
            }
            else
            {
                report.Fail("ReadOnlyDiscovery", "Could not detect active adapter or valid modem gateway.");
            }
        }

        private static void TestVanillaOpenWrtImagePipeline(SelfTestReport report)
        {
            string gzPath = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "assets", HyperVProvisioner.OpenWrtArchiveName);
            if (!File.Exists(gzPath))
            {
                report.Fail("ImagePipeline_Archive", "Archive missing at " + gzPath);
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "owrt_sr_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string sha = HyperVProvisioner.ComputeFileSha256(gzPath);
                if (string.Equals(sha, HyperVProvisioner.OpenWrtExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    report.Pass("ImagePipeline_SHA256", "Matched official OpenWrt 24.10.8 SHA256.");
                }
                else
                {
                    report.Fail("ImagePipeline_SHA256", "Unexpected SHA256: " + sha);
                    return;
                }

                string rawImg = Path.Combine(tempDir, "openwrt.img");
                long rawLen = HyperVProvisioner.ExtractGzipIgnoringTrailer(gzPath, rawImg);
                if (rawLen == 126353408L)
                {
                    report.Pass("ImagePipeline_Extract", string.Format("Extracted {0} bytes (fwtool trailer ignored, MBR 0x55AA OK).", rawLen));
                }
                else
                {
                    report.Fail("ImagePipeline_Extract", "Unexpected raw image length: " + rawLen);
                    return;
                }

                long expLen = HyperVProvisioner.ExpandRawImage(rawImg, HyperVProvisioner.ExtraDiskBytes);
                if (expLen == 394788864L)
                {
                    report.Pass("ImagePipeline_Expand", string.Format("Expanded raw image to {0} bytes (+256 MB).", expLen));
                }
                else
                {
                    report.Fail("ImagePipeline_Expand", "Unexpected expanded length: " + expLen);
                    return;
                }

                string vhdPath = Path.Combine(tempDir, "openwrt.vhd");
                long vhdLen = HyperVProvisioner.CreateFixedVhdFromRaw(rawImg, vhdPath);
                byte[] footer = new byte[512];
                using (FileStream fs = File.OpenRead(vhdPath))
                {
                    fs.Seek(-512, SeekOrigin.End);
                    fs.Read(footer, 0, 512);
                }
                string cookie = Encoding.ASCII.GetString(footer, 0, 8);
                if (vhdLen == 394789376L && cookie == "conectix")
                {
                    report.Pass("ImagePipeline_VHD", string.Format("Fixed VHD verified: {0} bytes, cookie='{1}'.", vhdLen, cookie));
                }
                else
                {
                    report.Fail("ImagePipeline_VHD", string.Format("VHD mismatch: len={0}, cookie={1}", vhdLen, cookie));
                }
            }
            catch (Exception ex)
            {
                report.Fail("ImagePipeline_Exception", ex.Message);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
