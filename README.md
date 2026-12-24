<p align="center">
  <img src="assets/app-icon.png" width="96" alt="OpenWrt Side-Router Icon" />
</p>

<h1 align="center">OpenWrt Side-Router</h1>

<p align="center">
  <strong>Transparent Hyper-V OpenWrt x86_64 Bypass Gateway for Windows — with a Native GUI, Automatic Subnet Sync, and Zero TUN/TAP Adapters</strong>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20x64-0F172A?style=flat-square&logo=windows" alt="Windows x64" />
  <img src="https://img.shields.io/badge/Hypervisor-Hyper--V%20Gen%201-38BDF8?style=flat-square" alt="Hyper-V" />
  <img src="https://img.shields.io/badge/OpenWrt-24.10.8%20x86__64-10B981?style=flat-square" alt="OpenWrt 24.10.8" />
  <img src="https://img.shields.io/badge/Runtime-Zero%20External%20Deps-6366F1?style=flat-square" alt="Zero Deps" />
  <img src="https://img.shields.io/badge/License-MIT-F59E0B?style=flat-square" alt="MIT License" />
</p>

<p align="center">
  <a href="https://github.com/tonysingleboy1993-code/OpenWrt-SideRouter/releases/latest"><strong>Download Latest Installer (OpenWrt-SideRouter-Setup.exe)</strong></a>
  &nbsp;&middot;&nbsp;
  <a href="docs/ARCHITECTURE.md">Architecture Deep Dive</a>
</p>

---

## Preview

<p align="center">
  <img src="assets/gui-preview.png" width="760" alt="OpenWrt Side-Router GUI Dashboard" />
</p>

## What Is OpenWrt Side-Router?

OpenWrt Side-Router places a clean, **vanilla OpenWrt 24.10.8 x86_64** virtual machine transparently between your physical modem/router and your Windows PC using Hyper-V's External virtual switch.

Unlike traditional client-side tools that inject virtual TUN/TAP adapters into Windows, this architecture routes traffic at the **L2/L3 network gateway level** — so **every** Windows application, background service, and strict system process traverses OpenWrt transparently.

Because the VM ships completely clean (no bundled proxy plugins, no hardcoded credentials, no pre-installed opinionated packages), you have a full OpenWrt router ready for whatever you want to install: **AdGuard Home**, **WireGuard**, **OpenVPN**, **Tailscale**, **SQM QoS**, custom firewall rules, DNS filtering, VLAN experiments, or home-lab routing.

## Topology

```mermaid
flowchart LR
    M["Modem / Router<br/>192.168.x.1<br/>(Upstream DHCP)"] <--> SW["Hyper-V External vSwitch<br/>OpenWrt-External"]
    SW <--> O["OpenWrt 24.10.8 x86_64 VM<br/>192.168.x.50<br/>(DHCP Off, Masq + MSS Clamp)"]
    SW <--> W["Windows Host<br/>192.168.x.51<br/>(GW -> 192.168.x.50)"]
```

## Why This Project Stands Out

Most OpenWrt-on-Windows guides on GitHub are manual walkthroughs with hardcoded `192.168.1.x` scripts, fragile SSH bootstrap steps, or bloated pre-configured VM images. OpenWrt Side-Router solves those engineering problems natively:

| Capability | Typical GitHub Guides | OpenWrt Side-Router |
| --- | --- | --- |
| **Traffic Capture** | Virtual TUN/TAP drivers that system services may bypass | **True L2/L3 gateway routing** via Hyper-V External vSwitch (zero extra TUN/TAP adapters) |
| **First-Boot Provisioning** | Manual console typing or hardcoded SSH passwords | **Headless COM1 named-pipe automation** (`\\.\pipe\openwrt_console`) — configures OpenWrt with zero IP conflict |
| **Multi-Modem / Subnet Support** | Hardcoded to `192.168.1.1` (breaks on `192.168.8.1`, `10.0.0.1`, etc.) | **Automatic any-subnet detection & live resync** (including collision avoidance for `.50`/`.51`) |
| **User Experience** | Separate `.ps1` scripts and terminal prompts | **Single native Windows GUI** (`Enable` / `Disable & Restore DHCP` + system tray + live topology card) |
| **Side-Router Stability** | Raw single-arm bridge often drops long WebSockets after ~10s | **Kernel & firewall reliability tuning** (`masq=1`, `mtu_fix=1`, `forward=ACCEPT`, `send_redirects=0`, conntrack/keepalive/MTU probing) |
| **Packaging & Cleanliness** | Requires .NET SDK, QEMU, 7-Zip, or pre-bloated VHDX images | **Self-contained installer + pure C# image pipeline** (RFC 1952 gzip parser ignoring fwtool trailers, fixed VHD `conectix` footer, SHA256 verification) |

## Quick Start

1. Download **`OpenWrt-SideRouter-Setup.exe`** from [GitHub Releases](https://github.com/tonysingleboy1993-code/OpenWrt-SideRouter/releases/latest).
2. Run the installer as **Administrator** and launch **OpenWrt Side-Router** from the Desktop icon.
3. Click **Setup / Provision VM** once.
   - If Hyper-V is not enabled yet, the app enables `Microsoft-Hyper-V-All` and asks for a single reboot.
   - The official vanilla OpenWrt 24.10.8 image is verified via SHA256, extracted, expanded by **+256 MB**, converted to a dynamic `.vhdx`, and attached to a Generation 1 VM (`512 MB` RAM, `1 vCPU`, COM1 pipe).
4. Click **Enable Side-Router** to boot OpenWrt, auto-detect your modem subnet, sync UCI/firewall/sysctl over COM1, and route Windows traffic transparently through OpenWrt.
5. Click **Open LuCI Web Panel** (`http://<OpenWrt-IP>`) to install any packages or rules you want.
6. Click **Disable & Restore DHCP** at any time for an instant, clean rollback to direct modem DHCP.

## Requirements

- Windows 10 or Windows 11 (64-bit, Pro/Enterprise/Education with Hyper-V)
- Hardware virtualization enabled in BIOS/UEFI (`Intel VT-x` / `AMD-V`)
- Active Ethernet connection bridged to Hyper-V External vSwitch
- Administrator privileges for provisioning and network switching

## Build from Source

No .NET SDK, Visual Studio, QEMU, or 7-Zip is required. The project compiles cleanly using Windows' built-in .NET Framework `csc.exe` (C# 5) and Inno Setup 6/7.

```powershell
# Compile app, download/verify official OpenWrt 24.10.8, run --self-test, and build installer
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Optional: reuse an already-downloaded official archive
powershell -ExecutionPolicy Bypass -File .\build.ps1 -OpenWrtArchiveSource "D:\path\to\openwrt-24.10.8-x86-64-generic-ext4-combined.img.gz"

# Preview the GUI without modifying any network settings
.\build\OpenWrtSideRouter.exe --preview

# Run automated unit + image-pipeline tests
.\build\OpenWrtSideRouter.exe --self-test
```

## Security & Privacy

- Ships **only** the official vanilla OpenWrt 24.10.8 x86_64 image verified against SHA256 `23872c64fdb66d0765e0d17f71453a66e7a91e9ecb10606d5f738e6d166e14ae`.
- Contains **zero** personal VPN configs, credentials, or third-party proxy bundles.
- Open source under the [MIT License](LICENSE).

---

## معرفی کوتاه (فارسی)

پروژه اپن‌ورت ساید‌روتر یک برنامه گرافیکی بومی برای ویندوز است که سیستم‌عامل خام و رسمی اپن‌ورت را روی بستر هایپروی به‌صورت شفاف بین مودم و کامپیوتر قرار می‌دهد. بدون ساختن کارت شبکه مجازی اضافه در ویندوز، تمام ترافیک سیستم از سطح درگاه شبکه عبور می‌کند تا هر افزونه، فایروال یا سرویسی که دوست دارید روی اپن‌ورت نصب و مدیریت کنید. تشخیص خودکار رنج آی‌پی مودم، تنظیم بی‌دردسر از طریق لوله سریال و بازگشت تک‌کلیکی به حالت عادی از ویژگی‌های کلیدی این ابزار است.
