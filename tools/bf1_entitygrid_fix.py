#!/usr/bin/env python3
"""
BF1 离线独立服 / 房主模式 · Frostbite SpatialEntityGrid 4096 越界崩服运行时热修复

根因（bf1_no_drm.exe 5161504, PE TimeDateStamp 0x6B04315C）：
  Frostbite 引擎的 EntityGrid 空间查询队列定长 4096 (0x1000) 槽位：
    - 分配器 (+0x10db4ec) 原子递增 [grid + 0x182080]，超过 4096 时返回 NULL 但计数器继续增长；
    - 帧同步 (+0x10e3040) 取走 [grid + 0x182080] 到 EBP，却漏写 min(EBP, 0x1000) 钳位：
        1) 将未钳位的 count (>4096) 写入高水位 [grid + 0x18a104]；
        2) 回收循环 (+0x10e30bf) 执行 dec ebp; mov [r14+rbp*8+0x17a080], rbx 越界覆写 activeList；
    - 实体销毁清理 (+0x10e2b83 / +0x10dcf47) 按 [grid + 0x18a104] 遍历 4096 槽位数组，
      读到越界 NULL 指针触发 0xC0000005 读取 0x0000000000000008 崩服。

本热修复仅在内存中打 3 处极简补丁（不修改任何磁盘文件，可重复幂等执行）：
  1) +0x10e3049: 钳位 EBP <= 0x1000 且高水位 ECX <= 0x1000（根治越界回收与计数溢出）
  2) +0x10e2b80: 实体清理循环 #2 增加 r8 == NULL 安全跳过
  3) +0x10dcf44: 实体清理循环 #1 增加 r9 == NULL 安全跳过
"""

import argparse
import ctypes
from ctypes import wintypes
import os
import struct
import sys
import time
from typing import Dict, List, Optional, Tuple

k32 = ctypes.WinDLL("kernel32", use_last_error=True)

PROCESS_ALL_NEEDED = 0x0438  # QUERY_INFO | VM_OPERATION | VM_READ | VM_WRITE
THREAD_SUSPEND_RESUME = 0x0002
TH32CS_SNAPPROCESS = 0x02
TH32CS_SNAPTHREAD = 0x04
TH32CS_SNAPMODULE = 0x08
TH32CS_SNAPMODULE32 = 0x10
INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value
MEM_COMMIT_RESERVE = 0x3000
PAGE_EXECUTE_READWRITE = 0x40
PAGE_EXECUTE_READ = 0x20

CAVE_MAGIC = b"BF1_EGRID4096_FIX_V1"
CAVE_MAGIC_OFF = 0xF00
TARGET_PROCS = {"bf1_no_drm.exe", "bf1.exe"}

# Verified patch sites for BF1 5161504 (bf1_no_drm.exe)
SITE1_RVA = 0x10E3049
SITE1_ORIG = bytes.fromhex("41 8b 86 04 a1 18 00 8b cd 3b c5 0f 47 c8")  # 14 bytes
SITE1_RET_RVA = 0x10E3057

SITE2_RVA = 0x10E2B80
SITE2_ORIG = bytes.fromhex("4d 8b 01 41 8b 48 08 85 c9 74 22")  # 11 bytes
SITE2_CONT_RVA = 0x10E2B8B
SITE2_SKIP_RVA = 0x10E2BAD

SITE3_RVA = 0x10DCF44
SITE3_ORIG = bytes.fromhex("4d 8b 0a 41 8b 41 08 85 c0 74 24")  # 11 bytes
SITE3_CONT_RVA = 0x10DCF4F
SITE3_SKIP_RVA = 0x10DCF73

SITES = [
    ("sync_clamp_4096", SITE1_RVA, SITE1_ORIG, 0x00),
    ("cleanup2_nullguard", SITE2_RVA, SITE2_ORIG, 0x40),
    ("cleanup1_nullguard", SITE3_RVA, SITE3_ORIG, 0x80),
]


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD), ("th32DefaultHeapID", ctypes.POINTER(wintypes.ULONG)),
        ("th32ModuleID", wintypes.DWORD), ("cntThreads", wintypes.DWORD),
        ("th32ParentProcessID", wintypes.DWORD), ("pcPriClassBase", wintypes.LONG),
        ("dwFlags", wintypes.DWORD), ("szExeFile", wintypes.WCHAR * 260),
    ]


class THREADENTRY32(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD),
        ("th32ThreadID", wintypes.DWORD), ("th32OwnerProcessID", wintypes.DWORD),
        ("tpBasePri", wintypes.LONG), ("tpDeltaPri", wintypes.LONG),
        ("dwFlags", wintypes.DWORD),
    ]


class MODULEENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD), ("th32ModuleID", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD), ("GlblcntUsage", wintypes.DWORD),
        ("ProccntUsage", wintypes.DWORD), ("modBaseAddr", ctypes.POINTER(ctypes.c_byte)),
        ("modBaseSize", wintypes.DWORD), ("hModule", wintypes.HMODULE),
        ("szModule", wintypes.WCHAR * 256), ("szExePath", wintypes.WCHAR * 260),
    ]


k32.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
k32.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
k32.Process32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
k32.Process32FirstW.restype = wintypes.BOOL
k32.Process32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
k32.Process32NextW.restype = wintypes.BOOL
k32.Thread32First.argtypes = [wintypes.HANDLE, ctypes.POINTER(THREADENTRY32)]
k32.Thread32First.restype = wintypes.BOOL
k32.Thread32Next.argtypes = [wintypes.HANDLE, ctypes.POINTER(THREADENTRY32)]
k32.Thread32Next.restype = wintypes.BOOL
k32.Module32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(MODULEENTRY32W)]
k32.Module32FirstW.restype = wintypes.BOOL
k32.Module32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(MODULEENTRY32W)]
k32.Module32NextW.restype = wintypes.BOOL
k32.CloseHandle.argtypes = [wintypes.HANDLE]
k32.CloseHandle.restype = wintypes.BOOL
k32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
k32.OpenProcess.restype = wintypes.HANDLE
k32.OpenThread.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
k32.OpenThread.restype = wintypes.HANDLE
k32.SuspendThread.argtypes = [wintypes.HANDLE]
k32.SuspendThread.restype = wintypes.DWORD
k32.ResumeThread.argtypes = [wintypes.HANDLE]
k32.ResumeThread.restype = wintypes.DWORD
k32.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
k32.ReadProcessMemory.restype = wintypes.BOOL
k32.WriteProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
k32.WriteProcessMemory.restype = wintypes.BOOL
k32.VirtualAllocEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_size_t, wintypes.DWORD, wintypes.DWORD]
k32.VirtualAllocEx.restype = ctypes.c_void_p
k32.VirtualProtectEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_size_t, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]
k32.VirtualProtectEx.restype = wintypes.BOOL
k32.FlushInstructionCache.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_size_t]
k32.FlushInstructionCache.restype = wintypes.BOOL


def rel32(src_va: int, inst_len: int, dst_va: int) -> bytes:
    delta = dst_va - (src_va + inst_len)
    if not (-0x80000000 <= delta <= 0x7FFFFFFF):
        raise OverflowError(f"rel32 out of range: 0x{src_va:x} -> 0x{dst_va:x} (delta=0x{delta:x})")
    return struct.pack("<i", delta)


def build_trampoline_page(exe_base: int, cave_va: int) -> bytes:
    page = bytearray(b"\xCC" * 0x1000)

    # Stub 1 @ cave_va + 0x00: clamp EBP <= 0x1000 and ECX <= 0x1000
    s1_va = cave_va + 0x00
    s1 = bytearray()
    s1 += bytes.fromhex("81 fd 00 10 00 00")        # cmp ebp, 0x1000
    s1 += bytes.fromhex("76 05")                    # jbe +5
    s1 += bytes.fromhex("bd 00 10 00 00")           # mov ebp, 0x1000
    s1 += bytes.fromhex("41 8b 86 04 a1 18 00")     # mov eax, [r14 + 0x18a104]
    s1 += bytes.fromhex("8b cd")                    # mov ecx, ebp
    s1 += bytes.fromhex("3b c5")                    # cmp eax, ebp
    s1 += bytes.fromhex("0f 47 c8")                 # cmova ecx, eax
    s1 += bytes.fromhex("81 f9 00 10 00 00")        # cmp ecx, 0x1000
    s1 += bytes.fromhex("76 05")                    # jbe +5
    s1 += bytes.fromhex("b9 00 10 00 00")           # mov ecx, 0x1000
    s1 += b"\xE9" + rel32(s1_va + len(s1), 5, exe_base + SITE1_RET_RVA)
    assert len(s1) == 45
    page[0x00 : 0x00 + len(s1)] = s1

    # Stub 2 @ cave_va + 0x40: NULL guard on r8 = [r9] at +0x10e2b80
    s2_va = cave_va + 0x40
    s2 = bytearray()
    s2 += bytes.fromhex("4d 8b 01")                 # mov r8, [r9]
    s2 += bytes.fromhex("4d 85 c0")                 # test r8, r8
    s2 += bytes.fromhex("74 0d")                    # jz .skip (off 21)
    s2 += bytes.fromhex("41 8b 48 08")              # mov ecx, [r8 + 8]
    s2 += bytes.fromhex("85 c9")                    # test ecx, ecx
    s2 += bytes.fromhex("74 05")                    # jz .skip (off 21)
    s2 += b"\xE9" + rel32(s2_va + len(s2), 5, exe_base + SITE2_CONT_RVA)
    assert len(s2) == 21
    s2 += b"\xE9" + rel32(s2_va + len(s2), 5, exe_base + SITE2_SKIP_RVA)
    assert len(s2) == 26
    page[0x40 : 0x40 + len(s2)] = s2

    # Stub 3 @ cave_va + 0x80: NULL guard on r9 = [r10] at +0x10dcf44
    s3_va = cave_va + 0x80
    s3 = bytearray()
    s3 += bytes.fromhex("4d 8b 0a")                 # mov r9, [r10]
    s3 += bytes.fromhex("4d 85 c9")                 # test r9, r9
    s3 += bytes.fromhex("74 0d")                    # jz .skip (off 21)
    s3 += bytes.fromhex("41 8b 41 08")              # mov eax, [r9 + 8]
    s3 += bytes.fromhex("85 c0")                    # test eax, eax
    s3 += bytes.fromhex("74 05")                    # jz .skip (off 21)
    s3 += b"\xE9" + rel32(s3_va + len(s3), 5, exe_base + SITE3_CONT_RVA)
    assert len(s3) == 21
    s3 += b"\xE9" + rel32(s3_va + len(s3), 5, exe_base + SITE3_SKIP_RVA)
    assert len(s3) == 26
    page[0x80 : 0x80 + len(s3)] = s3

    page[CAVE_MAGIC_OFF : CAVE_MAGIC_OFF + len(CAVE_MAGIC)] = CAVE_MAGIC
    return bytes(page)


def read_mem(h, va: int, size: int) -> Optional[bytes]:
    buf = (ctypes.c_char * size)()
    n = ctypes.c_size_t(0)
    if not k32.ReadProcessMemory(h, ctypes.c_void_p(va), buf, size, ctypes.byref(n)) or n.value != size:
        return None
    return buf.raw


def write_mem(h, va: int, data: bytes) -> bool:
    n = ctypes.c_size_t(0)
    return bool(k32.WriteProcessMemory(h, ctypes.c_void_p(va), data, len(data), ctypes.byref(n)) and n.value == len(data))


def alloc_near(h, exe_base: int, exe_size: int) -> int:
    # Search aligned 64 KB candidates within +-1 GB of exe_base for 5-byte E9 rel32 reachability
    candidates = []
    # Prefer just above exe image end, then below exe_base
    start_hi = ((exe_base + exe_size + 0xFFFF) & ~0xFFFF)
    for step in range(0, 0x40000000, 0x10000):
        candidates.append(start_hi + step)
        if exe_base > 0x20000 + step:
            candidates.append(((exe_base - 0x10000 - step) & ~0xFFFF))
    for addr in candidates:
        p = k32.VirtualAllocEx(h, ctypes.c_void_p(addr), 0x1000, MEM_COMMIT_RESERVE, PAGE_EXECUTE_READWRITE)
        if p:
            p_int = int(p)
            if abs(p_int - (exe_base + SITE1_RVA)) < 0x7E000000:
                return p_int
    raise RuntimeError("无法在 ±2GB 范围内为 EntityGrid 热修复分配跳板内存页")


def find_exe_module(pid: int) -> Optional[Tuple[str, int, int]]:
    snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid)
    if not snap or snap == INVALID_HANDLE_VALUE:
        return None
    me = MODULEENTRY32W()
    me.dwSize = ctypes.sizeof(me)
    try:
        if k32.Module32FirstW(snap, ctypes.byref(me)):
            while True:
                name = me.szModule.lower()
                if name in TARGET_PROCS:
                    base = ctypes.cast(me.modBaseAddr, ctypes.c_void_p).value
                    return (me.szModule, int(base), int(me.modBaseSize))
                if not k32.Module32NextW(snap, ctypes.byref(me)):
                    break
    finally:
        k32.CloseHandle(snap)
    return None


def find_bf1_pids() -> List[int]:
    snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if not snap or snap == INVALID_HANDLE_VALUE:
        return []
    pe = PROCESSENTRY32W()
    pe.dwSize = ctypes.sizeof(pe)
    out: List[int] = []
    try:
        if k32.Process32FirstW(snap, ctypes.byref(pe)):
            while True:
                if pe.szExeFile.lower() in TARGET_PROCS:
                    out.append(int(pe.th32ProcessID))
                if not k32.Process32NextW(snap, ctypes.byref(pe)):
                    break
    finally:
        k32.CloseHandle(snap)
    return out


def list_threads(pid: int) -> List[int]:
    snap = k32.CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0)
    if not snap or snap == INVALID_HANDLE_VALUE:
        return []
    te = THREADENTRY32()
    te.dwSize = ctypes.sizeof(te)
    tids: List[int] = []
    try:
        if k32.Thread32First(snap, ctypes.byref(te)):
            while True:
                if te.th32OwnerProcessID == pid:
                    tids.append(int(te.th32ThreadID))
                if not k32.Thread32Next(snap, ctypes.byref(te)):
                    break
    finally:
        k32.CloseHandle(snap)
    return tids


def is_site_already_patched(h, site_va: int, cave_off: int) -> bool:
    cur = read_mem(h, site_va, 5)
    if not cur or cur[0] != 0xE9:
        return False
    disp = struct.unpack("<i", cur[1:5])[0]
    target = site_va + 5 + disp
    cave_va = target - cave_off
    sig = read_mem(h, cave_va + CAVE_MAGIC_OFF, len(CAVE_MAGIC))
    return sig == CAVE_MAGIC


def patch_pid(pid: int) -> Tuple[bool, str]:
    mod = find_exe_module(pid)
    if not mod:
        return False, f"PID={pid}: 未找到 bf1_no_drm.exe 模块（进程可能尚未初始化完成）"
    mod_name, exe_base, exe_size = mod

    h = k32.OpenProcess(PROCESS_ALL_NEEDED, False, pid)
    if not h:
        err = ctypes.get_last_error()
        return False, f"PID={pid}: OpenProcess 失败 (err={err}，请以管理员身份或同权限运行)"

    try:
        # Check if already patched (idempotent!)
        already = [is_site_already_patched(h, exe_base + rva, coff) for _, rva, _, coff in SITES]
        if all(already):
            return True, f"PID={pid} ({mod_name} @ 0x{exe_base:x}): 已打过 EntityGrid 4096 补丁（跳过重复写入）"

        # Verify exact original bytes at every site before touching anything!
        for label, rva, orig, _ in SITES:
            cur = read_mem(h, exe_base + rva, len(orig))
            if cur != orig:
                got = cur.hex(" ") if cur else "UNREADABLE"
                return False, f"PID={pid}: {label} (+0x{rva:x}) 字节不匹配（可能游戏版本不同或已被其它补丁修改）: got=[{got}]"

        # Allocate near code cave and write verified trampolines BEFORE detouring
        cave_va = alloc_near(h, exe_base, exe_size)
        tramp_page = build_trampoline_page(exe_base, cave_va)
        if not write_mem(h, cave_va, tramp_page):
            return False, f"PID={pid}: 写入跳板页 0x{cave_va:x} 失败"
        old_prot_cave = wintypes.DWORD(0)
        k32.VirtualProtectEx(h, ctypes.c_void_p(cave_va), 0x1000, PAGE_EXECUTE_READ, ctypes.byref(old_prot_cave))
        k32.FlushInstructionCache(h, ctypes.c_void_p(cave_va), 0x1000)

        # Build the 3 site patches (5-byte E9 + NOP padding)
        site_patches: List[Tuple[int, bytes]] = []
        for _, rva, orig, coff in SITES:
            va = exe_base + rva
            patch = b"\xE9" + rel32(va, 5, cave_va + coff) + b"\x90" * (len(orig) - 5)
            assert len(patch) == len(orig)
            site_patches.append((va, patch))

        # Suspend threads briefly (~1ms) so no thread executes mid-patch!
        suspended = []
        for tid in list_threads(pid):
            th = k32.OpenThread(THREAD_SUSPEND_RESUME, False, tid)
            if th:
                if k32.SuspendThread(th) != 0xFFFFFFFF:
                    suspended.append(th)
                else:
                    k32.CloseHandle(th)
        try:
            for va, patch in site_patches:
                old_p = wintypes.DWORD(0)
                if not k32.VirtualProtectEx(h, ctypes.c_void_p(va), len(patch), PAGE_EXECUTE_READWRITE, ctypes.byref(old_p)):
                    raise RuntimeError(f"VirtualProtectEx 失败 @ 0x{va:x} (err={ctypes.get_last_error()})")
                try:
                    if not write_mem(h, va, patch):
                        raise RuntimeError(f"WriteProcessMemory 失败 @ 0x{va:x} (err={ctypes.get_last_error()})")
                finally:
                    tmp = wintypes.DWORD(0)
                    k32.VirtualProtectEx(h, ctypes.c_void_p(va), len(patch), old_p.value, ctypes.byref(tmp))
                    k32.FlushInstructionCache(h, ctypes.c_void_p(va), len(patch))
        finally:
            for th in suspended:
                k32.ResumeThread(th)
                k32.CloseHandle(th)

        return True, f"PID={pid} ({mod_name} @ 0x{exe_base:x}): EntityGrid 4096 防崩热修复已生效 (cave=0x{cave_va:x}, 3/3 站点)"
    finally:
        k32.CloseHandle(h)


def verify_pe_offline(exe_path: str) -> bool:
    with open(exe_path, "rb") as f:
        pe = f.read()
    pe_off = struct.unpack_from("<I", pe, 0x3C)[0]
    ts = struct.unpack_from("<I", pe, pe_off + 8)[0]
    nsec = struct.unpack_from("<H", pe, pe_off + 6)[0]
    osz = struct.unpack_from("<H", pe, pe_off + 20)[0]
    secs = []
    for i in range(nsec):
        s = pe_off + 24 + osz + i * 40
        vsz, va, rsz, rp = struct.unpack_from("<IIII", pe, s + 8)
        secs.append((va, va + max(vsz, rsz), rp, rsz))

    def pe_read(rva: int, sz: int) -> bytes:
        for lo, hi, rp, rsz in secs:
            if lo <= rva and rva + sz <= lo + rsz:
                return pe[rp + (rva - lo) : rp + (rva - lo) + sz]
        raise KeyError(f"RVA 0x{rva:x} 不在任何 PE 节中")

    print(f"[OFFLINE VERIFY] {exe_path} (PE TimeDateStamp=0x{ts:08X})")
    all_ok = True
    for label, rva, orig, _ in SITES:
        got = pe_read(rva, len(orig))
        ok = (got == orig)
        all_ok = all_ok and ok
        print(f"  [{'OK' if ok else 'MISMATCH'}] {label:20s} @ +0x{rva:07x} ({len(orig)}B)")
        if not ok:
            print(f"      expected: {orig.hex(' ')}")
            print(f"      actual  : {got.hex(' ')}")

    # Also test trampoline builder math with a synthetic base & cave!
    fake_base = 0x140000000
    fake_cave = 0x144100000
    page = build_trampoline_page(fake_base, fake_cave)
    assert page[CAVE_MAGIC_OFF : CAVE_MAGIC_OFF + len(CAVE_MAGIC)] == CAVE_MAGIC
    # Verify exact jump targets decoded back from assembled bytes
    d1 = struct.unpack_from("<i", page, 0x00 + 41)[0]
    assert fake_cave + 0x00 + 45 + d1 == fake_base + SITE1_RET_RVA
    d2c = struct.unpack_from("<i", page, 0x40 + 17)[0]
    d2s = struct.unpack_from("<i", page, 0x40 + 22)[0]
    assert fake_cave + 0x40 + 21 + d2c == fake_base + SITE2_CONT_RVA
    assert fake_cave + 0x40 + 26 + d2s == fake_base + SITE2_SKIP_RVA
    d3c = struct.unpack_from("<i", page, 0x80 + 17)[0]
    d3s = struct.unpack_from("<i", page, 0x80 + 22)[0]
    assert fake_cave + 0x80 + 21 + d3c == fake_base + SITE3_CONT_RVA
    assert fake_cave + 0x80 + 26 + d3s == fake_base + SITE3_SKIP_RVA
    print("  [OK] 全部 3 组跳板机器码与相对跳转偏移数学回读 100% 精确！")
    return all_ok


def main() -> int:
    ap = argparse.ArgumentParser(description="BF1 EntityGrid 4096 溢出防崩服运行时热修复")
    ap.add_argument("--pid", type=int, action="append", default=[], help="指定目标 bf1_no_drm.exe PID（可重复）")
    ap.add_argument("--all", action="store_true", help="自动扫描并修补当前运行中的全部 bf1_no_drm.exe 进程")
    ap.add_argument("--wait-sec", type=float, default=0.0, help="最多等待进程与模块就绪的秒数")
    ap.add_argument("--verify-pe", type=str, default="", help="离线校验磁盘上的 bf1_no_drm.exe 特征字节与跳板偏移")
    args = ap.parse_args()

    if args.verify_pe:
        return 0 if verify_pe_offline(args.verify_pe) else 1

    deadline = time.time() + max(0.0, args.wait_sec)
    while True:
        pids = list(dict.fromkeys(args.pid)) if args.pid else find_bf1_pids()
        if pids:
            any_ok = False
            all_ok = True
            msgs = []
            for pid in pids:
                ok, msg = patch_pid(pid)
                msgs.append((ok, msg))
                if ok:
                    any_ok = True
                else:
                    all_ok = False
            if all_ok or time.time() >= deadline:
                for ok, msg in msgs:
                    print(("[OK] " if ok else "[WARN] ") + msg)
                return 0 if any_ok else 1
        elif time.time() >= deadline:
            print("[WARN] 未检测到正在运行的 bf1_no_drm.exe 进程。")
            return 1
        time.sleep(0.5)


if __name__ == "__main__":
    sys.exit(main())
