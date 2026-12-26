#!/usr/bin/env python3
"""
BF1 离线版 · 仅人类玩家无限血量（纯内存、绝不影响任何 Bot）

适配 Misaka BF1BOT v0.5 (0x6B272CE1) / v0.5.1 (0x6B288950)
支持：
  - 独立服务器模式 (UseDedicatedServer=1，自动锁定 -server 进程)
  - 主菜单房主模式 (UseDedicatedServer=0，自动锁定 Host 进程)
  - 绝不修改游戏磁盘文件；自动跟踪重生与切图；按回车暂停/恢复，按 q 恢复默认血量并退出。
"""

import argparse
import ctypes
from ctypes import wintypes
import http.client
import json
import msvcrt
import os
import re
import struct
import sys
import time
from typing import Dict, List, Optional, Tuple

k32 = ctypes.WinDLL("kernel32", use_last_error=True)
ntdll = ctypes.WinDLL("ntdll", use_last_error=True)

PROCESS_QUERY_INFORMATION = 0x0400
PROCESS_VM_READ = 0x0010
PROCESS_VM_WRITE = 0x0020
PROCESS_VM_OPERATION = 0x0008
TH32CS_SNAPPROCESS = 0x02
TH32CS_SNAPMODULE = 0x08
TH32CS_SNAPMODULE32 = 0x10
INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value

# Verified BF1 5161504 runtime RVAs (shared by both -server and Host)
OFF_BF1_SERVER_PLAYER_VT = 0x02B49810
OFF_BF1_SOLDIER_VT       = 0x02C6C608
OFF_BF1_HEALTH_COMP_VT   = 0x02CC65B0
OFF_BF1_GAME_CONTEXT_PTR = 0x039C62E0
OFF_PMGR_ALL_PLAYERS     = 0x270
OFF_PMGR_HUMAN_PLAYERS   = 0x2C0
OFF_SP_NAME              = 0x40
OFF_CP_SOLDIER           = 0x1D18
OFF_SOLDIER_HEALTH_COMP  = 0x210

# Verified Misaka dinput8.dll RVAs by PE TimeDateStamp
PROFILES: Dict[int, Dict[str, int]] = {
    0x6B288950: {  # v0.5.1
        "rva_bf1_exe_base":       0x00469708,
        "rva_bot_count":          0x074FE660,
        "rva_client_player_ptrs": 0x07522050,
        "rva_candidate_array":    0x07750DC0,
        "rva_candidate_count":    0x07522860,
    },
    0x6B272CE1: {  # v0.5
        "rva_bf1_exe_base":       0x004628D8,
        "rva_bot_count":          0x074F7E30,
        "rva_client_player_ptrs": 0x0751B820,
        "rva_candidate_array":    0x0774A590,
        "rva_candidate_count":    0x0751C030,
    },
}

MIN_MOD_SIZE = 0x8000000
TARGET_PROCS = {"bf1_no_drm.exe", "bf1.exe"}
DEFAULT_CONFIG_TXT = r"E:\SteamLibrary\steamapps\common\Battlefield 1\config.txt"
GOD_HP = 9999.0


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD), ("th32DefaultHeapID", ctypes.POINTER(wintypes.ULONG)),
        ("th32ModuleID", wintypes.DWORD), ("cntThreads", wintypes.DWORD),
        ("th32ParentProcessID", wintypes.DWORD), ("pcPriClassBase", wintypes.LONG),
        ("dwFlags", wintypes.DWORD), ("szExeFile", wintypes.WCHAR * 260),
    ]


class MODULEENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD), ("th32ModuleID", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD), ("GlblcntUsage", wintypes.DWORD),
        ("ProccntUsage", wintypes.DWORD), ("modBaseAddr", ctypes.POINTER(ctypes.c_byte)),
        ("modBaseSize", wintypes.DWORD), ("hModule", wintypes.HMODULE),
        ("szModule", wintypes.WCHAR * 256), ("szExePath", wintypes.WCHAR * 260),
    ]


class PBI(ctypes.Structure):
    _fields_ = [
        ("Reserved1", ctypes.c_void_p), ("PebBaseAddress", ctypes.c_void_p),
        ("Reserved2", ctypes.c_void_p * 2), ("UniqueProcessId", ctypes.c_void_p),
        ("Reserved3", ctypes.c_void_p),
    ]


k32.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
k32.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
k32.Process32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
k32.Process32FirstW.restype = wintypes.BOOL
k32.Process32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
k32.Process32NextW.restype = wintypes.BOOL
k32.Module32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(MODULEENTRY32W)]
k32.Module32FirstW.restype = wintypes.BOOL
k32.Module32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(MODULEENTRY32W)]
k32.Module32NextW.restype = wintypes.BOOL
k32.CloseHandle.argtypes = [wintypes.HANDLE]
k32.CloseHandle.restype = wintypes.BOOL
k32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
k32.OpenProcess.restype = wintypes.HANDLE
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
k32.ReadProcessMemory.restype = wintypes.BOOL
k32.WriteProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
k32.WriteProcessMemory.restype = wintypes.BOOL
ntdll.NtQueryInformationProcess.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.ULONG, ctypes.POINTER(wintypes.ULONG)]
ntdll.NtQueryInformationProcess.restype = ctypes.c_long


def read_mem(h, addr: int, size: int) -> Optional[bytes]:
    if addr < 0x10000 or addr > 0x7FFFFFFFFFFF:
        return None
    buf = (ctypes.c_char * size)()
    n = ctypes.c_size_t(0)
    if not k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, size, ctypes.byref(n)) or n.value != size:
        return None
    return buf.raw


def write_mem(h, addr: int, data: bytes) -> bool:
    if addr < 0x10000 or addr > 0x7FFFFFFFFFFF:
        return False
    n = ctypes.c_size_t(0)
    return bool(k32.WriteProcessMemory(h, ctypes.c_void_p(addr), data, len(data), ctypes.byref(n)) and n.value == len(data))


def read_u64(h, addr: int) -> int:
    b = read_mem(h, addr, 8)
    return struct.unpack("<Q", b)[0] if b else 0


def read_u32(h, addr: int) -> int:
    b = read_mem(h, addr, 4)
    return struct.unpack("<I", b)[0] if b else 0


def read_cmdline(pid: int) -> str:
    h = k32.OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, False, pid)
    if not h:
        return ""
    try:
        pbi = PBI()
        rlen = wintypes.ULONG(0)
        if ntdll.NtQueryInformationProcess(h, 0, ctypes.byref(pbi), ctypes.sizeof(pbi), ctypes.byref(rlen)) != 0 or not pbi.PebBaseAddress:
            return ""
        pp = read_u64(h, int(pbi.PebBaseAddress) + 0x20)
        us = read_mem(h, pp + 0x70, 16)
        if not us:
            return ""
        length, _maxlen, ptr = struct.unpack("<HH4xQ", us)
        if not ptr or length == 0 or length > 32768:
            return ""
        raw = read_mem(h, ptr, length)
        return raw.decode("utf-16-le", errors="replace") if raw else ""
    finally:
        k32.CloseHandle(h)


def enum_modules(pid: int) -> List[Tuple[str, int, int]]:
    snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid)
    if not snap or snap == INVALID_HANDLE_VALUE:
        return []
    out: List[Tuple[str, int, int]] = []
    me = MODULEENTRY32W()
    me.dwSize = ctypes.sizeof(me)
    try:
        if k32.Module32FirstW(snap, ctypes.byref(me)):
            while True:
                base = ctypes.cast(me.modBaseAddr, ctypes.c_void_p).value
                out.append((me.szModule.lower(), int(base), int(me.modBaseSize)))
                if not k32.Module32NextW(snap, ctypes.byref(me)):
                    break
    finally:
        k32.CloseHandle(snap)
    return out


def read_player_name_from_config(cfg_path: str) -> str:
    try:
        with open(cfg_path, "r", encoding="utf-8", errors="ignore") as f:
            for line in f:
                m = re.match(r"^\s*Name\s*=\s*(\S+)", line)
                if m:
                    return m.group(1).strip()
    except Exception:
        pass
    return ""


def fetch_live_human_names(host: str = "127.0.0.1", port: int = 10721) -> List[str]:
    """Read live non-bot human player names directly from BF1BOT dedicated panel /api/state."""
    conn = None
    try:
        conn = http.client.HTTPConnection(host, port, timeout=1.2)
        conn.request("GET", "/api/state")
        resp = conn.getresponse()
        if resp.status != 200:
            return []
        data = json.loads(resp.read().decode("utf-8", errors="ignore"))
        match = data.get("match") or {}
        names: List[str] = []
        for p in match.get("players") or []:
            if not p.get("bot"):
                dn = str(p.get("displayName") or "").strip()
                if dn and dn not in names:
                    names.append(dn)
        for a in match.get("adminList") or []:
            dn = str(a.get("displayName") or "").strip()
            if dn and dn not in names:
                names.append(dn)
        return names
    except Exception:
        return []
    finally:
        if conn:
            try:
                conn.close()
            except Exception:
                pass


def build_candidate_names(explicit_name: str, cfg_path: str) -> List[str]:
    if explicit_name:
        return [explicit_name.strip()]
    ordered: List[str] = []
    seen = set()

    def add(n: str) -> None:
        s = (n or "").strip()
        if s and s.lower() not in seen and not s.lower().startswith("bf1bot_"):
            seen.add(s.lower())
            ordered.append(s)

    for n in fetch_live_human_names():
        add(n)
    add(read_player_name_from_config(cfg_path))
    add(os.environ.get("COMPUTERNAME", ""))
    add(os.environ.get("USERNAME", ""))
    if not ordered:
        ordered.append("NieRMHY")
    return ordered


def find_target_process() -> Optional[Tuple[int, str, int, int, int]]:
    """Find authoritative BF1 process: prefers -server over Host; ignores pure -Client.ServerIp."""
    snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if not snap or snap == INVALID_HANDLE_VALUE:
        return None
    pe = PROCESSENTRY32W()
    pe.dwSize = ctypes.sizeof(pe)
    servers = []
    hosts = []
    try:
        if k32.Process32FirstW(snap, ctypes.byref(pe)):
            while True:
                if pe.szExeFile.lower() in TARGET_PROCS:
                    pid = int(pe.th32ProcessID)
                    cl = read_cmdline(pid).lower()
                    if "-client.serverip" in cl:
                        pass
                    else:
                        mods = enum_modules(pid)
                        d8 = next((m for m in mods if m[0] in ("dinput8.dll", "bf1bot.dll") and m[2] >= MIN_MOD_SIZE), None)
                        exe_mod = next((m for m in mods if m[0] in TARGET_PROCS), None)
                        if d8 and exe_mod:
                            h = k32.OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, False, pid)
                            ts = 0
                            if h:
                                try:
                                    hdr = read_mem(h, d8[1], 0x400)
                                    if hdr and hdr[:2] == b"MZ":
                                        po = struct.unpack_from("<I", hdr, 0x3C)[0]
                                        if po + 12 <= len(hdr):
                                            ts = struct.unpack_from("<I", hdr, po + 8)[0]
                                finally:
                                    k32.CloseHandle(h)
                            if ts in PROFILES:
                                info = (pid, "-server" if re.search(r"(?:^|\s)-server(?:\s|$)", cl) else "host", exe_mod[1], d8[1], ts)
                                if info[1] == "-server":
                                    servers.append(info)
                                else:
                                    hosts.append(info)
                if not k32.Process32NextW(snap, ctypes.byref(pe)):
                    break
    finally:
        k32.CloseHandle(snap)
    if servers:
        return servers[-1]
    if hosts:
        return hosts[-1]
    return None


def find_human_soldier(
    h, bf1_base: int, d8_base: int, prof: Dict[str, int], target_names: List[str], strict_name: bool = False
) -> Tuple[int, int, str]:
    """Return (ServerPlayer*, ServerSoldierEntity*, matched_name) ONLY for a human player."""
    targets_lower = {n.lower() for n in target_names if n}
    sp_vt_target = bf1_base + OFF_BF1_SERVER_PLAYER_VT
    sol_vt_target = bf1_base + OFF_BF1_SOLDIER_VT

    # Collect known bot ServerPlayer pointers so we NEVER match a bot
    bot_ptrs = set()
    bot_cnt = min(read_u32(h, d8_base + prof["rva_bot_count"]), 260)
    raw_bots = read_mem(h, d8_base + prof["rva_client_player_ptrs"], max(bot_cnt, 16) * 8)
    if raw_bots:
        for i in range(len(raw_bots) // 8):
            p = struct.unpack_from("<Q", raw_bots, i * 8)[0]
            if p:
                bot_ptrs.add(p)

    def read_sp_name(sp: int) -> str:
        raw = read_mem(h, sp + OFF_SP_NAME, 64)
        if not raw:
            return ""
        end = raw.find(b"\x00")
        if end > 0:
            return raw[:end].decode("utf-8", errors="replace").strip()
        return ""

    def check_player(sp: int, from_human_table: bool = False) -> Optional[Tuple[int, int, str]]:
        if not sp or sp in bot_ptrs:
            return None
        if read_u64(h, sp) != sp_vt_target:
            return None
        name = read_sp_name(sp)
        if not name or name.lower().startswith("bf1bot_"):
            return None
        if strict_name:
            if name.lower() not in targets_lower:
                return None
        else:
            if not from_human_table and targets_lower and name.lower() not in targets_lower:
                return None
        sol = read_u64(h, sp + OFF_CP_SOLDIER)
        if not sol or read_u64(h, sol) != sol_vt_target:
            return (sp, 0, name)
        return (sp, sol, name)

    # 1. Primary path: ServerPlayerManager.m_HumanPlayers (+0x2C0) & m_AllPlayers (+0x270, up to 256 slots)
    gctx = read_u64(h, bf1_base + OFF_BF1_GAME_CONTEXT_PTR)
    pmgr = read_u64(h, gctx + 0x68) if gctx else 0
    if pmgr:
        human_arr = read_u64(h, pmgr + OFF_PMGR_HUMAN_PLAYERS)
        if 0x1000000 < human_arr < 0x7FFFFFFFFFFF:
            peek = read_mem(h, human_arr, 32 * 8)
            if peek:
                for i in range(32):
                    sp = struct.unpack_from("<Q", peek, i * 8)[0]
                    if not sp:
                        continue
                    res = check_player(sp, from_human_table=True)
                    if res:
                        return res

        all_arr = read_u64(h, pmgr + OFF_PMGR_ALL_PLAYERS)
        if 0x1000000 < all_arr < 0x7FFFFFFFFFFF:
            peek = read_mem(h, all_arr, 256 * 8)
            if peek:
                for i in range(256):
                    sp = struct.unpack_from("<Q", peek, i * 8)[0]
                    if not sp:
                        continue
                    res = check_player(sp, from_human_table=False)
                    if res:
                        return res

    # 2. Fallback: scan Misaka's CANDIDATE_ARRAY
    cand_cnt = min(read_u32(h, d8_base + prof["rva_candidate_count"]), 300)
    if cand_cnt > 0:
        raw_c = read_mem(h, d8_base + prof["rva_candidate_array"], cand_cnt * 0x48)
        if raw_c:
            for i in range(cand_cnt):
                pp = struct.unpack_from("<Q", raw_c, i * 0x48)[0]
                res = check_player(pp, from_human_table=False)
                if res:
                    return res

    return (0, 0, "")


def locate_health_component(h, bf1_base: int, soldier: int) -> Tuple[int, float, float]:
    """Scan ServerSoldierEntity for valid HealthComponent* (exact verified offset +0x210 first)."""
    hc_vt_exact = bf1_base + OFF_BF1_HEALTH_COMP_VT
    preferred = [OFF_SOLDIER_HEALTH_COMP, 0x1D0, 0x208, 0x218, 0x1C8, 0x1D8]
    candidate_offsets = preferred + [o for o in range(0x160, 0x340, 8) if o not in preferred]
    valid_max_hps = {100.0, 200.0, 300.0, 400.0, 500.0, 1000.0, GOD_HP}
    for off in candidate_offsets:
        hc = read_u64(h, soldier + off)
        if hc < 0x1000000 or hc > 0x7FFFFFFFFFFF:
            continue
        vt = read_u64(h, hc)
        if not (bf1_base < vt < bf1_base + 0x04000000):
            continue
        raw = read_mem(h, hc + 0x20, 8)
        if not raw:
            continue
        hp, max_hp = struct.unpack("<ff", raw)
        if vt == hc_vt_exact and 0.0 <= hp <= max_hp + 0.5 and max_hp >= 50.0:
            return (hc, hp, max_hp)
        if 0.0 < hp <= max_hp + 0.1 and any(abs(max_hp - v) < 0.5 for v in valid_max_hps):
            return (hc, hp, max_hp)
    return (0, 0.0, 0.0)


def main() -> int:
    ap = argparse.ArgumentParser(description="BF1 Offline Human-Player-Only Infinite HP")
    ap.add_argument("--name", default="", help="玩家游戏内名称（默认从 config.txt 读取）")
    ap.add_argument("--config", default=DEFAULT_CONFIG_TXT, help="BF1 config.txt 路径")
    ap.add_argument("--probe", action="store_true", help="仅只读探测，不写入内存")
    ap.add_argument("--hp", type=float, default=GOD_HP, help="锁定血量值（默认 9999）")
    args = ap.parse_args()

    candidate_names = build_candidate_names(args.name, args.config)
    god_val = float(args.hp)
    print("============================================================")
    print(f"  BF1 离线版 · 仅人类玩家无限血量 (匹配名称: {', '.join(candidate_names)})")
    print("  特性: 纯内存 | 自动识别 10721 在线真人名与电脑名 | 绝不影响人机")
    if args.probe:
        print("  模式: [只读探测 --probe]")
    else:
        print("  控制: 按 [Enter] 暂停/开启 | 按 [Q] 还原100血并退出")
    print("============================================================\n")

    enabled = True
    cur_pid = 0
    h = None
    last_hc = 0
    last_status = ""
    last_name_refresh = time.time()

    try:
        while True:
            # Handle non-blocking keypresses
            if not args.probe and msvcrt.kbhit():
                ch = msvcrt.getwch().lower()
                if ch == "q":
                    if h and last_hc:
                        write_mem(h, last_hc + 0x20, struct.pack("<ff", 100.0, 100.0))
                        print("\n[还原] 已将玩家血量恢复为 100/100，退出。")
                    break
                elif ch in ("\r", "\n", " "):
                    enabled = not enabled
                    if not enabled and h and last_hc:
                        write_mem(h, last_hc + 0x20, struct.pack("<ff", 100.0, 100.0))
                    print(f"\n[状态切换] 玩家无限血量 -> {'已开启 (ON)' if enabled else '已暂停 (OFF，已恢复100血)'}")

            info = find_target_process()
            if not info:
                if h:
                    k32.CloseHandle(h)
                    h = None
                    cur_pid = 0
                    last_hc = 0
                st = "[等待] 未检测到运行中的 BF1BOT v0.5/v0.5.1 服务端或房主进程..."
                if st != last_status:
                    print(st, flush=True)
                    last_status = st
                if args.probe:
                    return 1
                time.sleep(1.0)
                continue

            pid, role, exe_base, d8_base, ts = info
            if pid != cur_pid:
                if h:
                    k32.CloseHandle(h)
                access = PROCESS_VM_READ | PROCESS_QUERY_INFORMATION
                if not args.probe:
                    access |= PROCESS_VM_WRITE | PROCESS_VM_OPERATION
                h = k32.OpenProcess(access, False, pid)
                if not h:
                    print(f"[错误] 无法打开进程 PID={pid} (err={ctypes.get_last_error()})，请右键以管理员身份运行！", flush=True)
                    if args.probe:
                        return 2
                    time.sleep(2.0)
                    continue
                cur_pid = pid
                last_hc = 0
                print(f"[锁定进程] PID={pid} ({role}), bf1_base={hex(exe_base)}, dinput8={hex(d8_base)} (ts={hex(ts)})", flush=True)

            prof = PROFILES[ts]
            sp, sol, matched_name = find_human_soldier(
                h, exe_base, d8_base, prof, candidate_names, strict_name=bool(args.name)
            )
            if not sp:
                if not args.name and (time.time() - last_name_refresh) >= 3.0:
                    fresh = build_candidate_names("", args.config)
                    if fresh != candidate_names:
                        candidate_names = fresh
                    last_name_refresh = time.time()
                st = f"[待命] 进程 PID={pid} 运行中，等待人类玩家连接进服务器..."
                if st != last_status:
                    print(st, flush=True)
                    last_status = st
                if args.probe:
                    return 0
                time.sleep(0.5)
                continue

            if not sol:
                st = f"[已识别玩家] 找到人类玩家「{matched_name}」(SP={hex(sp)})，等待点击部署进战场..."
                if st != last_status:
                    print(st, flush=True)
                    last_status = st
                if args.probe:
                    return 0
                time.sleep(0.3)
                continue

            hc, hp, max_hp = locate_health_component(h, exe_base, sol)
            if not hc:
                st = f"[待命] 已找到玩家「{matched_name}」Soldier={hex(sol)}，等待 HealthComponent 就绪..."
                if st != last_status:
                    print(st, flush=True)
                    last_status = st
                if args.probe:
                    return 0
                time.sleep(0.2)
                continue

            last_hc = hc
            if args.probe:
                print(f"[PROBE OK] 人类玩家={matched_name} SP={hex(sp)} Soldier={hex(sol)} HealthComp={hex(hc)} HP={hp:.1f}/{max_hp:.1f}")
                return 0

            if enabled:
                if hp < god_val - 1.0 or max_hp < god_val - 1.0:
                    write_mem(h, hc + 0x20, struct.pack("<ff", god_val, god_val))
                st = f"[生效中] 玩家「{matched_name}」已锁定无敌 ({god_val:.0f}/{god_val:.0f} HP) | Soldier={hex(sol)} HealthComp={hex(hc)}"
                if st != last_status:
                    print(st, flush=True)
                    last_status = st
            time.sleep(0.03)
    except KeyboardInterrupt:
        if h and last_hc:
            write_mem(h, last_hc + 0x20, struct.pack("<ff", 100.0, 100.0))
            print("\n[还原] 已恢复 100/100 HP 并退出。")
    finally:
        if h:
            k32.CloseHandle(h)
    return 0


if __name__ == "__main__":
    sys.exit(main())
