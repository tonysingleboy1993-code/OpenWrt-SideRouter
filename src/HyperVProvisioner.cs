using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenWrtSideRouter
{
    public static class HyperVProvisioner
    {
        public const string OpenWrtArchiveName = "openwrt-24.10.8-x86-64-generic-ext4-combined.img.gz";
        public const string OpenWrtDownloadUrl =
            "https://downloads.openwrt.org/releases/24.10.8/targets/x86/64/openwrt-24.10.8-x86-64-generic-ext4-combined.img.gz";
        public const string OpenWrtExpectedSha256 =
            "23872c64fdb66d0765e0d17f71453a66e7a91e9ecb10606d5f738e6d166e14ae";
        public const long ExtraDiskBytes = 256L * 1024L * 1024L;

        public static string DefaultDataDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "OpenWrt-SideRouter");
            }
        }

        public static string ComputeFileSha256(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        /// <summary>
        /// Decompresses an OpenWrt .img.gz archive using RFC 1952 header parsing + DeflateStream,
        /// cleanly ignoring any trailing fwtool signature metadata appended after the gzip stream.
        /// </summary>
        public static long ExtractGzipIgnoringTrailer(string gzPath, string outImgPath)
        {
            using (FileStream input = File.OpenRead(gzPath))
            {
                int id1 = input.ReadByte();
                int id2 = input.ReadByte();
                int cm = input.ReadByte();
                int flg = input.ReadByte();
                if (id1 != 0x1F || id2 != 0x8B || cm != 8)
                {
                    throw new InvalidDataException("Invalid gzip header signature.");
                }

                // Skip MTIME (4), XFL (1), OS (1).
                input.Seek(6, SeekOrigin.Current);

                // FEXTRA
                if ((flg & 0x04) != 0)
                {
                    int xlenLo = input.ReadByte();
                    int xlenHi = input.ReadByte();
                    int xlen = xlenLo | (xlenHi << 8);
                    input.Seek(xlen, SeekOrigin.Current);
                }

                // FNAME
                if ((flg & 0x08) != 0)
                {
                    while (input.ReadByte() > 0) { }
                }

                // FCOMMENT
                if ((flg & 0x10) != 0)
                {
                    while (input.ReadByte() > 0) { }
                }

                // FHCRC
                if ((flg & 0x02) != 0)
                {
                    input.Seek(2, SeekOrigin.Current);
                }

                long totalWritten = 0;
                byte[] buffer = new byte[65536];

                using (DeflateStream deflate = new DeflateStream(input, CompressionMode.Decompress))
                using (FileStream output = File.Create(outImgPath))
                {
                    int read;
                    while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        totalWritten += read;
                    }
                }

                // Verify MBR boot signature 0x55 0xAA at bytes 510..511.
                using (FileStream check = File.OpenRead(outImgPath))
                {
                    if (check.Length < 512)
                    {
                        throw new InvalidDataException("Extracted disk image is unexpectedly small.");
                    }
                    check.Seek(510, SeekOrigin.Begin);
                    int b510 = check.ReadByte();
                    int b511 = check.ReadByte();
                    if (b510 != 0x55 || b511 != 0xAA)
                    {
                        throw new InvalidDataException("Extracted OpenWrt image is missing MBR signature 0x55AA.");
                    }
                }

                return totalWritten;
            }
        }

        public static long ExpandRawImage(string imgPath, long extraBytes)
        {
            long extraAligned = (extraBytes / 512L) * 512L;
            using (FileStream fs = new FileStream(imgPath, FileMode.Open, FileAccess.ReadWrite))
            {
                long newLen = fs.Length + extraAligned;
                fs.SetLength(newLen);
                return newLen;
            }
        }

        /// <summary>
        /// Appends a 512-byte big-endian Microsoft Fixed VHD footer ("conectix") to a raw image.
        /// </summary>
        public static long CreateFixedVhdFromRaw(string rawImgPath, string outVhdPath)
        {
            long rawSize;
            using (FileStream src = File.OpenRead(rawImgPath))
            {
                rawSize = src.Length;
            }

            if ((rawSize % 512L) != 0)
            {
                throw new InvalidDataException("Raw disk image size must be a multiple of 512 bytes.");
            }

            if (File.Exists(outVhdPath))
            {
                File.Delete(outVhdPath);
            }

            byte[] buffer = new byte[1024 * 1024];
            using (FileStream src = File.OpenRead(rawImgPath))
            using (FileStream dst = File.Create(outVhdPath))
            {
                int n;
                while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    dst.Write(buffer, 0, n);
                }

                byte[] footer = BuildFixedVhdFooter(rawSize);
                dst.Write(footer, 0, footer.Length);
            }

            return rawSize + 512L;
        }

        public static byte[] BuildFixedVhdFooter(long diskSize)
        {
            byte[] f = new byte[512];

            // Cookie "conectix"
            WriteAscii(f, 0, "conectix");
            // Features: reserved bit 1 must be set (0x00000002)
            WriteUInt32BE(f, 8, 0x00000002u);
            // File Format Version: 1.0 (0x00010000)
            WriteUInt32BE(f, 12, 0x00010000u);
            // Data Offset: 0xFFFFFFFFFFFFFFFF for fixed disks
            WriteUInt64BE(f, 16, 0xFFFFFFFFFFFFFFFFUL);
            // Timestamp: seconds since 2000-01-01 00:00:00 UTC
            DateTime epoch = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            uint ts = (uint)Math.Max(0, (DateTime.UtcNow - epoch).TotalSeconds);
            WriteUInt32BE(f, 24, ts);
            // Creator Application "owrt"
            WriteAscii(f, 28, "owrt");
            // Creator Version 1.0
            WriteUInt32BE(f, 32, 0x00010000u);
            // Creator Host OS "Wi2k"
            WriteAscii(f, 36, "Wi2k");
            // Original Size & Current Size
            WriteUInt64BE(f, 40, (ulong)diskSize);
            WriteUInt64BE(f, 48, (ulong)diskSize);
            // Disk Geometry (CHS) per Microsoft VHD spec
            ushort cylinders;
            byte heads;
            byte sectorsPerTrack;
            ComputeVhdChs(diskSize, out cylinders, out heads, out sectorsPerTrack);
            WriteUInt16BE(f, 56, cylinders);
            f[58] = heads;
            f[59] = sectorsPerTrack;
            // Disk Type: Fixed hard disk = 2
            WriteUInt32BE(f, 60, 2u);
            // Unique ID (16 bytes)
            byte[] guidBytes = Guid.NewGuid().ToByteArray();
            Buffer.BlockCopy(guidBytes, 0, f, 68, 16);
            // Saved State: 0
            f[84] = 0;

            // Ones-complement checksum over all 512 bytes with checksum field (64..67) zeroed.
            uint sum = 0;
            for (int i = 0; i < 512; i++)
            {
                sum += f[i];
            }
            WriteUInt32BE(f, 64, ~sum);

            return f;
        }

        private static void ComputeVhdChs(long diskSize, out ushort cylinders, out byte heads, out byte sectorsPerTrack)
        {
            long totalSectors = diskSize / 512L;
            if (totalSectors > 65535L * 16L * 255L)
            {
                totalSectors = 65535L * 16L * 255L;
            }

            long cylinderTimesHeads;
            if (totalSectors >= 65535L * 16L * 63L)
            {
                sectorsPerTrack = 255;
                heads = 16;
                cylinderTimesHeads = totalSectors / sectorsPerTrack;
            }
            else
            {
                sectorsPerTrack = 17;
                cylinderTimesHeads = totalSectors / sectorsPerTrack;
                heads = (byte)((cylinderTimesHeads + 1023L) / 1024L);
                if (heads < 4)
                {
                    heads = 4;
                }
                if (cylinderTimesHeads >= (heads * 1024L) || heads > 16)
                {
                    sectorsPerTrack = 31;
                    heads = 16;
                    cylinderTimesHeads = totalSectors / sectorsPerTrack;
                }
                if (cylinderTimesHeads >= (heads * 1024L))
                {
                    sectorsPerTrack = 63;
                    heads = 16;
                    cylinderTimesHeads = totalSectors / sectorsPerTrack;
                }
            }

            long cyl = cylinderTimesHeads / heads;
            if (cyl > 65535L) { cyl = 65535L; }
            if (cyl < 1L) { cyl = 1L; }
            cylinders = (ushort)cyl;
        }

        private static void WriteAscii(byte[] buf, int offset, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            Buffer.BlockCopy(bytes, 0, buf, offset, bytes.Length);
        }

        private static void WriteUInt16BE(byte[] buf, int offset, ushort value)
        {
            buf[offset] = (byte)((value >> 8) & 0xFF);
            buf[offset + 1] = (byte)(value & 0xFF);
        }

        private static void WriteUInt32BE(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)((value >> 24) & 0xFF);
            buf[offset + 1] = (byte)((value >> 16) & 0xFF);
            buf[offset + 2] = (byte)((value >> 8) & 0xFF);
            buf[offset + 3] = (byte)(value & 0xFF);
        }

        private static void WriteUInt64BE(byte[] buf, int offset, ulong value)
        {
            buf[offset] = (byte)((value >> 56) & 0xFF);
            buf[offset + 1] = (byte)((value >> 48) & 0xFF);
            buf[offset + 2] = (byte)((value >> 40) & 0xFF);
            buf[offset + 3] = (byte)((value >> 32) & 0xFF);
            buf[offset + 4] = (byte)((value >> 24) & 0xFF);
            buf[offset + 5] = (byte)((value >> 16) & 0xFF);
            buf[offset + 6] = (byte)((value >> 8) & 0xFF);
            buf[offset + 7] = (byte)(value & 0xFF);
        }

        public static List<PhysicalNicInfo> GetActivePhysicalAdapters()
        {
            List<PhysicalNicInfo> list = new List<PhysicalNicInfo>();
            string ps =
                "Get-NetAdapter -Physical -ErrorAction SilentlyContinue | "
                + "Where-Object { $_.Status -eq 'Up' } | "
                + "ForEach-Object { Write-Output ($_.Name + '|' + $_.InterfaceDescription + '|' + $_.Status + '|' + $_.LinkSpeed) }";
            CommandResult r = NetworkEngine.RunPowerShell(ps, 12000);
            if (!string.IsNullOrEmpty(r.StdOut))
            {
                string[] lines = r.StdOut.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    string[] cols = lines[i].Split('|');
                    if (cols.Length >= 3)
                    {
                        PhysicalNicInfo info = new PhysicalNicInfo();
                        info.Name = cols[0].Trim();
                        info.Description = cols[1].Trim();
                        info.Status = cols[2].Trim();
                        info.LinkSpeed = (cols.Length >= 4) ? cols[3].Trim() : "";
                        list.Add(info);
                    }
                }
            }
            return list;
        }

        public static string LocateOrDownloadOpenWrtArchive(string preferredDir, Action<string> log)
        {
            string[] candidates = new string[]
            {
                Path.Combine(preferredDir ?? "", OpenWrtArchiveName),
                Path.Combine(DefaultDataDir, OpenWrtArchiveName),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", OpenWrtArchiveName),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, OpenWrtArchiveName)
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                string p = candidates[i];
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                {
                    string sha = ComputeFileSha256(p);
                    if (string.Equals(sha, OpenWrtExpectedSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        if (log != null)
                        {
                            log("Verified bundled vanilla OpenWrt 24.10.8 archive (SHA256 OK).");
                        }
                        return p;
                    }
                    if (log != null)
                    {
                        log("Warning: archive checksum mismatch at " + p + "; skipping.");
                    }
                }
            }

            // Fallback: download from official OpenWrt releases server.
            string targetDir = string.IsNullOrEmpty(preferredDir) ? DefaultDataDir : preferredDir;
            Directory.CreateDirectory(targetDir);
            string destPath = Path.Combine(targetDir, OpenWrtArchiveName);
            if (log != null)
            {
                log("Downloading official OpenWrt 24.10.8 image from downloads.openwrt.org...");
            }

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            using (WebClient wc = new WebClient())
            {
                wc.DownloadFile(OpenWrtDownloadUrl, destPath);
            }

            string downloadedSha = ComputeFileSha256(destPath);
            if (!string.Equals(downloadedSha, OpenWrtExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(destPath);
                throw new InvalidDataException("Downloaded OpenWrt archive failed SHA256 verification.");
            }
            if (log != null)
            {
                log("Download verified (SHA256 OK).");
            }
            return destPath;
        }

        public static bool ProvisionEnvironment(
            string physicalAdapterName,
            Action<string> log,
            out bool rebootRequired,
            out string summary)
        {
            rebootRequired = false;
            summary = "";

            if (!NetworkEngine.IsElevated())
            {
                summary = "Administrator privileges are required to provision Hyper-V.";
                return false;
            }

            string preErr;
            if (!NetworkEngine.CheckVirtualizationPreFlight(out preErr))
            {
                summary = preErr;
                return false;
            }

            // Check Hyper-V feature state.
            CommandResult hvCheck = NetworkEngine.RunPowerShell(
                "$f = Get-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All -ErrorAction SilentlyContinue; "
                + "if ($f) { Write-Output ('HV=' + $f.State) } else { Write-Output 'HV=Unknown' }",
                20000);

            if (!hvCheck.StdOut.Contains("HV=Enabled"))
            {
                log("Enabling Windows Hyper-V feature (Microsoft-Hyper-V-All)...");
                CommandResult enableRes = NetworkEngine.RunPowerShell(
                    "Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All -All -NoRestart | Out-Null; "
                    + "bcdedit /set hypervisorlaunchtype auto | Out-Null; "
                    + "Write-Output 'ENABLED_NEEDS_REBOOT'",
                    180000);
                if (enableRes.StdOut.Contains("ENABLED_NEEDS_REBOOT"))
                {
                    rebootRequired = true;
                    summary = "Hyper-V has been enabled. Please reboot Windows, then open OpenWrt Side-Router again to finish provisioning.";
                    return true;
                }
                summary = "Could not enable Hyper-V: " + enableRes.StdErr;
                return false;
            }

            string dataDir = DefaultDataDir;
            Directory.CreateDirectory(dataDir);

            // Prepare clean dynamic .vhdx from vanilla OpenWrt 24.10.8 .img.gz.
            string vhdxPath = Path.Combine(dataDir, "OpenWrt-Gateway.vhdx");
            if (!File.Exists(vhdxPath))
            {
                string gzPath = LocateOrDownloadOpenWrtArchive(dataDir, log);
                string rawImg = Path.Combine(dataDir, "openwrt-tmp.img");
                string fixedVhd = Path.Combine(dataDir, "openwrt-tmp.vhd");

                try
                {
                    log("Extracting vanilla OpenWrt 24.10.8 image...");
                    long rawLen = ExtractGzipIgnoringTrailer(gzPath, rawImg);
                    log(string.Format("Extracted {0:N1} MB raw disk image.", rawLen / (1024.0 * 1024.0)));

                    log("Expanding raw image by +256 MB for user OpenWrt packages...");
                    long expandedLen = ExpandRawImage(rawImg, ExtraDiskBytes);
                    log(string.Format("Expanded raw disk image to {0:N1} MB.", expandedLen / (1024.0 * 1024.0)));

                    log("Building fixed VHD wrapper with Microsoft conectix footer...");
                    CreateFixedVhdFromRaw(rawImg, fixedVhd);

                    log("Converting fixed VHD to dynamic Hyper-V VHDX...");
                    string convPs = string.Format(
                        "Convert-VHD -Path '{0}' -DestinationPath '{1}' -VHDType Dynamic -ErrorAction Stop | Out-Null; Write-Output 'VHDX_OK'",
                        NetworkEngine.EscapePsSingle(fixedVhd),
                        NetworkEngine.EscapePsSingle(vhdxPath));
                    CommandResult convRes = NetworkEngine.RunPowerShell(convPs, 120000);
                    if (!convRes.StdOut.Contains("VHDX_OK"))
                    {
                        summary = "Convert-VHD failed: " + convRes.StdErr;
                        return false;
                    }
                }
                finally
                {
                    try { if (File.Exists(rawImg)) { File.Delete(rawImg); } } catch { }
                    try { if (File.Exists(fixedVhd)) { File.Delete(fixedVhd); } } catch { }
                }
            }
            else
            {
                log("Existing OpenWrt-Gateway.vhdx detected; reusing disk image.");
            }

            // Create External vSwitch + Generation 1 VM idempotently.
            string nicEsc = NetworkEngine.EscapePsSingle(physicalAdapterName);
            string vhdxEsc = NetworkEngine.EscapePsSingle(vhdxPath);
            string swEsc = NetworkEngine.EscapePsSingle(NetworkEngine.SwitchName);
            string vmEsc = NetworkEngine.EscapePsSingle(NetworkEngine.VmName);

            string createPs =
                "$ErrorActionPreference = 'Stop'\n"
                + "$sw = Get-VMSwitch -Name '" + swEsc + "' -ErrorAction SilentlyContinue\n"
                + "if (-not $sw) {\n"
                + "  New-VMSwitch -Name '" + swEsc + "' -NetAdapterName '" + nicEsc + "' -AllowManagementOS $true | Out-Null\n"
                + "  Start-Sleep -Seconds 3\n"
                + "}\n"
                + "$vm = Get-VM -Name '" + vmEsc + "' -ErrorAction SilentlyContinue\n"
                + "if (-not $vm) {\n"
                + "  New-VM -Name '" + vmEsc + "' -Generation 1 -MemoryStartupBytes 512MB -VHDPath '" + vhdxEsc + "' -SwitchName '" + swEsc + "' | Out-Null\n"
                + "  Set-VMProcessor -VMName '" + vmEsc + "' -Count 1 | Out-Null\n"
                + "  Set-VMMemory -VMName '" + vmEsc + "' -DynamicMemoryEnabled $false | Out-Null\n"
                + "  Set-VMComPort -VMName '" + vmEsc + "' -Number 1 -Path '\\\\.\\pipe\\openwrt_console' | Out-Null\n"
                + "  Set-VM -VMName '" + vmEsc + "' -AutomaticStartAction Start -AutomaticStartDelay 5 -AutomaticCheckpointsEnabled $false | Out-Null\n"
                + "}\n"
                + "Write-Output 'PROV_OK'\n";

            log("Creating External vSwitch '" + NetworkEngine.SwitchName + "' and VM '" + NetworkEngine.VmName + "'...");
            CommandResult createRes = NetworkEngine.RunPowerShell(createPs, 90000);
            if (!createRes.StdOut.Contains("PROV_OK"))
            {
                summary = "Hyper-V provisioning failed: " + createRes.StdErr;
                return false;
            }

            summary = "Provisioning complete! Click 'Enable Side-Router' to boot OpenWrt and route traffic.";
            return true;
        }

        public static bool UninstallEnvironment(Action<string> log, out string summary)
        {
            summary = "";
            if (!NetworkEngine.IsElevated())
            {
                summary = "Administrator privileges are required to uninstall the Hyper-V VM and switch.";
                return false;
            }

            // Always restore Windows network to DHCP first so user never loses internet.
            string restoreSummary;
            NetworkEngine.DisableAndRestore(log, out restoreSummary);
            if (log != null)
            {
                log(restoreSummary);
            }

            string swEsc = NetworkEngine.EscapePsSingle(NetworkEngine.SwitchName);
            string vmEsc = NetworkEngine.EscapePsSingle(NetworkEngine.VmName);
            string dirEsc = NetworkEngine.EscapePsSingle(DefaultDataDir);

            string ps =
                "$ErrorActionPreference = 'Continue'\n"
                + "$vm = Get-VM -Name '" + vmEsc + "' -ErrorAction SilentlyContinue\n"
                + "if ($vm) {\n"
                + "  if ($vm.State -eq 'Running') { Stop-VM -Name '" + vmEsc + "' -TurnOff -Force -ErrorAction SilentlyContinue | Out-Null }\n"
                + "  Remove-VM -Name '" + vmEsc + "' -Force -ErrorAction SilentlyContinue | Out-Null\n"
                + "}\n"
                + "$sw = Get-VMSwitch -Name '" + swEsc + "' -ErrorAction SilentlyContinue\n"
                + "if ($sw) { Remove-VMSwitch -Name '" + swEsc + "' -Force -ErrorAction SilentlyContinue | Out-Null }\n"
                + "if (Test-Path '" + dirEsc + "') { Remove-Item -Path '" + dirEsc + "' -Recurse -Force -ErrorAction SilentlyContinue }\n"
                + "Write-Output 'UNINSTALL_OK'\n";

            if (log != null)
            {
                log("Removing OpenWrt-Gateway VM, External vSwitch, and app data...");
            }
            CommandResult res = NetworkEngine.RunPowerShell(ps, 60000);
            if (res.StdOut.Contains("UNINSTALL_OK"))
            {
                summary = "Uninstall complete. Windows network restored to DHCP and OpenWrt VM/vSwitch removed.";
                return true;
            }

            summary = "Uninstall finished with warnings: " + res.StdErr;
            return false;
        }
    }
}
