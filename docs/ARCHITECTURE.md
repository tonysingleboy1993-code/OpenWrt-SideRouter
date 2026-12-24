# Architecture Deep Dive

This document explains the engineering decisions behind **OpenWrt Side-Router**.

## 1. Pure-Network Side-Router Topology (Zero TUN/TAP)

Instead of installing a user-mode virtual adapter in Windows, OpenWrt Side-Router creates a Hyper-V **External Virtual Switch** (`OpenWrt-External`) with `AllowManagementOS = $true`, sharing the physical NIC with:

- The Windows host OS (`vEthernet (OpenWrt-External)`)
- The **OpenWrt 24.10.8 x86_64** Generation 1 VM (`512 MB` static RAM, `1 vCPU`)

When **Enable Side-Router** is active:

- OpenWrt takes static IP `<prefix>.50/24` (or `.52` if the modem already uses `.50`) with its upstream gateway set to `<modem-ip>`, and its own DHCP/DHCPv6/RA servers **disabled** (`ignore='1'`) so it never fights the modem's DHCP server.
- Windows takes static IP `<prefix>.51/24` (or `.53` if the modem uses `.51`) with its default gateway pointing to OpenWrt.

When **Disable & Restore DHCP** is clicked:

- Static routes and manual IPv4 addresses are removed from the underlay adapter, MTU is ensured at `1500`, IPv6 binding is restored on that adapter, DHCP + automatic metric are re-enabled, and `ipconfig /renew` obtains a fresh lease directly from the modem.

## 2. Single-Arm Stability Tuning

In a single-arm side-router topology, packets enter and leave OpenWrt through the same `br-lan` interface. Without explicit tuning, asymmetric paths and ICMP redirects stall long-lived TCP/WebSocket streams after roughly 10 seconds.

The COM1 sync script applies these idempotent UCI and kernel settings on OpenWrt:

- **Firewall `lan` zone (resolved dynamically by name, never hardcoded index):**
  - `masq='1'` (guarantees symmetric return paths)
  - `mtu_fix='1'` (TCP MSS clamping)
  - `forward='ACCEPT'`
- **Kernel `/etc/sysctl.conf`:**
  - `net.ipv4.conf.{all,default,br-lan}.send_redirects=0`
  - `net.netfilter.nf_conntrack_tcp_timeout_established=7200`
  - `net.netfilter.nf_conntrack_udp_timeout=60`
  - `net.netfilter.nf_conntrack_udp_timeout_stream=180`
  - `net.ipv4.tcp_keepalive_time=60`, `tcp_keepalive_intvl=10`, `tcp_keepalive_probes=6`
  - `net.ipv4.tcp_mtu_probing=1`

## 3. Headless COM1 Serial Pipe Automation

Configuring a brand-new OpenWrt VM over the network risks colliding with the default `192.168.1.1` address on the user's modem. OpenWrt Side-Router avoids this entirely by binding VM COM1 to `\\.\pipe\openwrt_console` and talking directly to the guest shell via `NamedPipeClientStream` + Win32 `PeekNamedPipe` for non-blocking reads.

Key reliability details:

- Matches OpenWrt shell prompts (`root@OpenWrt:~#` and variants) after stripping ANSI escape sequences.
- Transfers the UCI/sysctl sync script in base64 chunks (with POSIX shell fallback) to avoid serial line-wrapping corruption.
- Detects command completion using unique line-anchored markers (`^__DONE_<ticks>__:(\d+)$`) so echoed command lines never trigger false matches.
- Performs an optional read-only `udhcpc` gateway probe when Windows is already pointing at a stale side-router gateway.

## 4. Pure C# OpenWrt Image Pipeline (Zero External Tools)

Official OpenWrt x86_64 `.img.gz` archives include a trailing fwtool signature block after the gzip stream, which causes strict gzip readers to fail with format errors. `HyperVProvisioner.cs` implements the entire pipeline in pure C# 5:

1. **SHA256 verification** against the official OpenWrt 24.10.8 hash (`23872c64fdb66d0765e0d17f71453a66e7a91e9ecb10606d5f738e6d166e14ae`).
2. **RFC 1952 header parsing + `DeflateStream`** decompression (handles `FEXTRA`, `FNAME`, `FCOMMENT`, `FHCRC` and ignores trailing fwtool metadata).
3. **MBR validation** (`0x55 0xAA` at offsets `510..511`).
4. **Raw disk expansion** (`+256 MB`, 512-byte aligned) so users have room for additional OpenWrt packages.
5. **Fixed VHD wrapper** appending a spec-compliant 512-byte big-endian Microsoft `conectix` footer (CHS geometry + ones-complement checksum).
6. **Hyper-V `Convert-VHD`** conversion to a compact dynamic `.vhdx`.

## 5. Self-Test & Preview Safety

- `--preview` opens the full GUI dashboard with simulated topology data without elevating or touching live network interfaces.
- `--screenshot <path>` renders the preview dashboard via `DrawToBitmap` for automated visual verification.
- `--self-test` executes unit tests for subnet planning (including `.50`/`.51` collision avoidance), vanilla OpenWrt script generation & cleanliness, read-only live NIC discovery, and the full gzip -> raw -> expand -> fixed VHD pipeline in an isolated temporary directory.
