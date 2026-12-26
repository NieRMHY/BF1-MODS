#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
BF1BOT v0.5.1 全地图全模式随机轮换守护 + 增强 Web 管理面板
===========================================================
功能：
1. 自动从本地 BF1BOT 独立服 (http://127.0.0.1:10721/api/state) 读取官方支持的全量地图与模式目录
   （32 张地图 × 6 种模式 = 117 组有效组合，绝不产生不支持的组合）。
2. 每次开服启动时自动随机抽取开局地图与模式（在客户端进服前完成切换），并把完整 32 格轮换列表
   填满全图全模式洗牌序列。
3. 每打完一局（match.generation 变化）自动重新洗牌并刷新下一张随机地图与模式（防连续重复同一张图）。
4. 在 http://127.0.0.1:10722/ 提供对原生 10721 管理界面的透明代理 + 无缝融合的「随机轮换与手动指定」面板：
   - 保留原生 10721 全部功能（玩家管理、Bot 数量、规则开关、实时 FPS/流量曲线等）
   - 支持在网页直接下拉选择全部 32 张地图及对应支持模式 -> 一键「设为下一张（不打断本局）」或「立即切换」
   - 支持开关「每局自动随机」「每次启动随机」、筛选参与随机的模式池、一键「重抽下一张」「立即随机切图」
5. 绑定独立服 PID 后，关服时自动退出，不留后台残留进程。
"""

from __future__ import annotations

import argparse
import ctypes
import http.client
import http.server
import json
import os
import random
import re
import socketserver
import sys
import threading
import time
import urllib.parse
from pathlib import Path
from typing import Any, Optional

DEFAULT_MODES = [
    "Conquest0",
    "Breakthrough0",
    "TeamDeathMatch0",
    "Domination0",
    "Rush0",
    "AirAssault0",
]

MODE_LABELS_ZH = {
    "Conquest0": "征服",
    "Breakthrough0": "行动模式",
    "TeamDeathMatch0": "团队死斗",
    "Domination0": "抢攻",
    "Rush0": "突袭",
    "AirAssault0": "空中突击",
}

MAP_LABELS_ZH = {
    "MP_Amiens": "亚眠",
    "MP_Chateau": "流血宴厅",
    "MP_Desert": "西奈沙漠",
    "MP_FaoFortress": "法欧堡",
    "MP_Forest": "阿尔贡森林",
    "MP_ItalianCoast": "帝国边境",
    "MP_MountainFort": "格拉巴山",
    "MP_Scar": "圣康坦的伤痕",
    "MP_Suez": "苏伊士",
    "MP_Giant": "庞然暗影",
    "MP_Shoveltown": "攻占托尔",
    "MP_Trench": "尼维尔之夜",
    "MP_Fields": "苏瓦松",
    "MP_Graveyard": "决裂",
    "MP_Underworld": "法乌克斯要塞",
    "MP_Verdun": "凡尔登高地",
    "MP_Bridge": "勃鲁西洛夫关口",
    "MP_Islands": "阿尔比恩",
    "MP_Ravines": "武普库夫山口",
    "MP_Tsaritsyn": "察里津",
    "MP_Valley": "加利西亚",
    "MP_Volga": "窝瓦河",
    "MP_Beachhead": "海丽丝岬",
    "MP_Harbor": "泽布吕赫",
    "MP_Naval": "黑尔戈兰湾",
    "MP_Ridge": "阿奇巴巴",
    "MP_Alps": "剃刀边缘",
    "MP_Blitz": "伦敦的呼唤：夜袭",
    "MP_Hell": "帕斯尚尔",
    "MP_London": "伦敦的呼唤：灾祸",
    "MP_Offensive": "索姆河",
    "MP_River": "卡波雷托",
}

MAX_ROTATION_SLOTS = 32


def is_pid_alive(pid: int) -> bool:
    if pid <= 0:
        return True
    if os.name == "nt":
        PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
        STILL_ACTIVE = 259
        kernel32 = ctypes.windll.kernel32
        h = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, int(pid))
        if not h:
            return False
        try:
            code = ctypes.c_ulong(0)
            if kernel32.GetExitCodeProcess(h, ctypes.byref(code)):
                return code.value == STILL_ACTIVE
            return False
        finally:
            kernel32.CloseHandle(h)
    try:
        os.kill(pid, 0)
        return True
    except OSError:
        return False


def read_config_bot_count(config_path: Optional[Path]) -> Optional[int]:
    if not config_path or not config_path.is_file():
        return None
    try:
        text = config_path.read_text(encoding="utf-8", errors="ignore")
        m = re.search(r"(?m)^\s*Count\s*=\s*(\d+)\s*$", text)
        if m:
            val = int(m.group(1))
            if 0 <= val <= 254:
                return val
    except Exception:
        pass
    return None


def map_label(code: str) -> str:
    return MAP_LABELS_ZH.get(code, code)


def mode_label(code: str) -> str:
    return MODE_LABELS_ZH.get(code, code)


class RotationController:
    def __init__(
        self,
        upstream: str,
        prefs_path: Path,
        config_path: Optional[Path],
        listen_port: int,
        server_pid: int = 0,
        ready_file: Optional[Path] = None,
        no_start_switch: bool = False,
    ) -> None:
        self.upstream = upstream.rstrip("/")
        parsed = urllib.parse.urlparse(self.upstream)
        self.upstream_host = parsed.hostname or "127.0.0.1"
        self.upstream_port = parsed.port or 10721
        self.upstream_origin = f"{parsed.scheme or 'http'}://{self.upstream_host}:{self.upstream_port}"
        self.prefs_path = prefs_path
        self.config_path = config_path
        self.listen_port = listen_port
        self.server_pid = server_pid
        self.ready_file = ready_file
        self.no_start_switch = no_start_switch

        self.lock = threading.RLock()
        self.stop_event = threading.Event()
        self.rng = random.SystemRandom()

        self.prefs: dict[str, Any] = self._load_prefs()
        self.catalog: list[dict[str, Any]] = []
        self.bag: list[tuple[str, str]] = []
        self.pinned_next: Optional[dict[str, str]] = None

        self.last_generation: Optional[int] = None
        self.last_applied_rev: Optional[int] = None
        self.native_override_gen: Optional[int] = None
        self.startup_done: bool = False
        self.bot_count_applied: bool = False
        self.fun_rules_applied: bool = False
        self.last_error: str = ""
        self.last_action_msg: str = "初始化中..."
        self.last_state: Optional[dict[str, Any]] = None
        self.last_token: str = ""
        self.recent_history: list[dict[str, Any]] = []

    def _load_prefs(self) -> dict[str, Any]:
        defaults = {
            "random_enabled": True,
            "random_on_start": True,
            "avoid_repeat_map": True,
            "apply_config_bot_count": True,
            "apply_fun_rules": True,
            "enabled_modes": list(DEFAULT_MODES),
        }
        if self.prefs_path.is_file():
            try:
                loaded = json.loads(self.prefs_path.read_text(encoding="utf-8"))
                if isinstance(loaded, dict):
                    defaults.update(loaded)
            except Exception:
                pass
        modes = [m for m in defaults.get("enabled_modes", DEFAULT_MODES) if m in DEFAULT_MODES]
        defaults["enabled_modes"] = modes if modes else list(DEFAULT_MODES)
        return defaults

    def _save_prefs(self) -> None:
        try:
            self.prefs_path.parent.mkdir(parents=True, exist_ok=True)
            self.prefs_path.write_text(
                json.dumps(self.prefs, ensure_ascii=False, indent=2) + "\n",
                encoding="utf-8",
            )
        except Exception as exc:
            self.last_error = f"保存偏好失败: {exc}"

    def _record_event(self, msg: str) -> None:
        ts = time.strftime("%H:%M:%S")
        self.last_action_msg = msg
        self.recent_history.insert(0, {"time": ts, "msg": msg})
        del self.recent_history[15:]
        print(f"[{ts}] {msg}", flush=True)

    # ---- Upstream HTTP helpers (use http.client to preserve exact header casing & Origin) ----
    def raw_upstream_request(
        self,
        method: str,
        path: str,
        body: Optional[bytes] = None,
        extra_headers: Optional[dict[str, str]] = None,
        timeout: float = 5.0,
    ) -> tuple[int, dict[str, str], bytes]:
        conn = http.client.HTTPConnection(self.upstream_host, self.upstream_port, timeout=timeout)
        try:
            conn.putrequest(method, path, skip_host=True, skip_accept_encoding=True)
            conn.putheader("Host", f"{self.upstream_host}:{self.upstream_port}")
            conn.putheader("Connection", "close")
            if body is not None:
                conn.putheader("Content-Length", str(len(body)))
            if extra_headers:
                for k, v in extra_headers.items():
                    conn.putheader(k, v)
            conn.endheaders(body)
            resp = conn.getresponse()
            raw = resp.read()
            hdrs = {k.lower(): v for k, v in resp.getheaders()}
            return resp.status, hdrs, raw
        finally:
            conn.close()

    def fetch_state(self, timeout: float = 4.0) -> tuple[Optional[dict[str, Any]], str]:
        try:
            status, hdrs, raw = self.raw_upstream_request("GET", "/api/state", timeout=timeout)
            if status != 200:
                self.last_error = f"GET /api/state HTTP {status}"
                return None, ""
            token = hdrs.get("x-bf1-panel", "")
            data = json.loads(raw.decode("utf-8"))
            self.last_state = data
            self.last_token = token
            if data.get("catalog"):
                self.catalog = data["catalog"]
            return data, token
        except Exception as exc:
            self.last_error = str(exc)
            return None, ""

    def send_command(
        self,
        action: str,
        generation: int,
        cmd_id: Any = "",
        name: Any = "",
        arg: Any = "",
        token: str = "",
        retries: int = 4,
    ) -> tuple[bool, Any]:
        last_reason = "unknown"
        cur_token = token or self.last_token
        cur_gen = generation
        cur_id = cmd_id
        for attempt in range(retries):
            body = "\n".join([str(action), str(cur_gen), str(cur_id), str(name), str(arg)]).encode("utf-8")
            hdrs = {
                "Origin": self.upstream_origin,
                "Referer": self.upstream_origin + "/",
                "Content-Type": "text/plain;charset=UTF-8",
                "X-BF1-Panel": cur_token,
            }
            try:
                status, _, raw = self.raw_upstream_request("POST", "/api/command", body=body, extra_headers=hdrs, timeout=5.0)
                payload = raw.decode("utf-8", errors="ignore").strip()
                if 200 <= status < 300:
                    try:
                        return True, json.loads(payload)
                    except Exception:
                        return True, payload
                last_reason = payload or f"HTTP {status}"
                if payload == "busy" and attempt + 1 < retries:
                    time.sleep(2.2)
                    continue
                if payload in ("stale", "forbidden") and attempt + 1 < retries:
                    st, tok = self.fetch_state()
                    if st and st.get("match"):
                        cur_token = tok
                        cur_gen = st["match"]["generation"]
                        if action in ("saveRotation", "chooseLevel"):
                            cur_id = st["match"]["rotationRevision"]
                        time.sleep(0.5)
                        continue
                return False, last_reason
            except Exception as exc:
                last_reason = str(exc)
                if attempt + 1 < retries:
                    time.sleep(1.0)
                    continue
                return False, last_reason
        return False, last_reason

    # ---- Pool & Shuffle Bag ----
    def valid_pool(self) -> list[tuple[str, str]]:
        enabled = set(self.prefs.get("enabled_modes", DEFAULT_MODES))
        pool: list[tuple[str, str]] = []
        for entry in self.catalog:
            m = entry.get("map")
            for mode in entry.get("modes", []):
                if m and mode in enabled:
                    pool.append((m, mode))
        if not pool:
            for entry in self.catalog:
                m = entry.get("map")
                for mode in entry.get("modes", []):
                    if m and mode:
                        pool.append((m, mode))
        return pool

    def is_valid_pair(self, map_name: str, mode_name: str) -> bool:
        for entry in self.catalog:
            if entry.get("map") == map_name and mode_name in entry.get("modes", []):
                return True
        return False

    def _refill_bag(self, pool: list[tuple[str, str]]) -> None:
        items = list(pool)
        self.rng.shuffle(items)
        self.bag = items

    def draw_random_pair(self, avoid_map: Optional[str] = None, avoid_pair: Optional[tuple[str, str]] = None) -> tuple[str, str]:
        pool = self.valid_pool()
        if not pool:
            raise RuntimeError("尚未获取到地图目录")
        pool_set = set(pool)
        self.bag = [p for p in self.bag if p in pool_set]
        if not self.bag:
            self._refill_bag(pool)

        avoid_rep = bool(self.prefs.get("avoid_repeat_map", True)) and avoid_map is not None
        if avoid_rep:
            for idx, item in enumerate(self.bag):
                if item[0] != avoid_map and item != avoid_pair:
                    return self.bag.pop(idx)
            # Refill fresh bag if remaining items are all the avoided map
            self._refill_bag(pool)
            for idx, item in enumerate(self.bag):
                if item[0] != avoid_map and item != avoid_pair:
                    return self.bag.pop(idx)

        if avoid_pair is not None and len(pool) > 1:
            for idx, item in enumerate(self.bag):
                if item != avoid_pair:
                    return self.bag.pop(idx)

        return self.bag.pop(0)

    def build_rotation_list(
        self,
        current_map: str,
        current_mode: str,
        next_pair: tuple[str, str],
    ) -> list[tuple[str, str]]:
        """Build a 32-slot full-map/full-mode shuffled rotation:
        slot 0 = current (preserves ongoing round without interruption)
        slot 1 = next_pair (pinned manual choice or freshly drawn random pair)
        slots 2..31 = diverse shuffled entries covering as many maps & modes as possible.
        """
        pool = self.valid_pool()
        rotation: list[tuple[str, str]] = [(current_map, current_mode), next_pair]

        # Build a diverse shuffled sequence prioritizing unseen maps first, then remaining combos
        shuffled = list(pool)
        self.rng.shuffle(shuffled)

        # Group by map to ensure maximum distinct map coverage in the 32-slot rotation
        by_map: dict[str, list[tuple[str, str]]] = {}
        for item in shuffled:
            by_map.setdefault(item[0], []).append(item)

        used_maps = {current_map, next_pair[0]}
        first_wave: list[tuple[str, str]] = []
        second_wave: list[tuple[str, str]] = []
        map_keys = list(by_map.keys())
        self.rng.shuffle(map_keys)

        for mk in map_keys:
            entries = by_map[mk]
            if mk not in used_maps:
                first_wave.append(entries[0])
                second_wave.extend(entries[1:])
            else:
                second_wave.extend(entries)

        self.rng.shuffle(first_wave)
        self.rng.shuffle(second_wave)
        candidates = first_wave + second_wave

        while len(rotation) < MAX_ROTATION_SLOTS and candidates:
            prev_map = rotation[-1][0]
            pick_idx = 0
            for idx, cand in enumerate(candidates):
                if cand[0] != prev_map and cand not in rotation[-3:]:
                    pick_idx = idx
                    break
            rotation.append(candidates.pop(pick_idx))

        # If pool has fewer than 32 entries (e.g., user enabled only AirAssault0), fill up cleanly without crashing
        return rotation[:MAX_ROTATION_SLOTS]

    def push_rotation(
        self,
        state: dict[str, Any],
        token: str,
        next_pair: tuple[str, str],
        reason_label: str,
    ) -> tuple[bool, Any]:
        match = state.get("match")
        if not match:
            return False, "对局尚未就绪"
        cur_map = match["map"]
        cur_mode = match["mode"]
        rot = self.build_rotation_list(cur_map, cur_mode, next_pair)
        arg_str = ";".join(f"{m}:{md}" for m, md in rot)
        ok, res = self.send_command(
            "saveRotation",
            match["generation"],
            match["rotationRevision"],
            "0",
            arg_str,
            token=token,
        )
        if ok:
            st2, _ = self.fetch_state()
            if st2 and st2.get("match"):
                self.last_applied_rev = st2["match"]["rotationRevision"]
                self.last_generation = st2["match"]["generation"]
            self.native_override_gen = None
            self._record_event(
                f"{reason_label}：下一张 -> {map_label(next_pair[0])} / {mode_label(next_pair[1])}（共 {len(rot)} 格轮换）"
            )
        else:
            self.last_error = f"saveRotation 失败: {res}"
        return ok, res

    def switch_to_pair(self, target_map: str, target_mode: str, label: str) -> tuple[bool, str]:
        with self.lock:
            state, token = self.fetch_state()
            if not state or not state.get("match"):
                return False, "独立服尚未进入对局"
            if not self.is_valid_pair(target_map, target_mode):
                return False, f"本地版不支持组合：{target_map} / {target_mode}"

            match = state["match"]
            # Check if target is already in existing rotation (faster, avoids extra 2s cooldown!)
            existing_slot = None
            for row in match.get("rotation", []):
                if row["map"] == target_map and row["mode"] == target_mode and not row.get("current"):
                    existing_slot = row["slot"]
                    break

            if existing_slot is None:
                ok, res = self.push_rotation(state, token, (target_map, target_mode), f"{label}(写入槽位)")
                if not ok:
                    return False, f"写入轮换失败：{res}"
                time.sleep(2.1)
                state, token = self.fetch_state()
                if not state or not state.get("match"):
                    return False, "刷新服务器状态失败"
                match = state["match"]
                existing_slot = 1

            ok, res = self.send_command(
                "chooseLevel",
                match["generation"],
                match["rotationRevision"],
                "",
                existing_slot,
                token=token,
            )
            if ok:
                self.pinned_next = None
                self._record_event(f"{label} -> {map_label(target_map)} / {mode_label(target_mode)}")
                return True, f"已切换到 {map_label(target_map)} · {mode_label(target_mode)}"
            return False, f"切换地图失败：{res}"

    def _apply_config_bots_once(self) -> None:
        if self.bot_count_applied or not self.prefs.get("apply_config_bot_count", True):
            return
        cfg_count = read_config_bot_count(self.config_path)
        if cfg_count is None:
            self.bot_count_applied = True
            return
        state, token = self.fetch_state()
        if not state or not state.get("match"):
            return
        match = state["match"]
        if match.get("targetBots") == cfg_count:
            self.bot_count_applied = True
            return
        ok, res = self.send_command("setBots", match["generation"], "", "", cfg_count, token=token)
        if ok:
            self.bot_count_applied = True
            self._record_event(f"已按 config.txt 应用默认人机数：{cfg_count}")
        else:
            self.last_error = f"应用默认人机数失败: {res}"

    def _write_ready_file(self, state: Optional[dict[str, Any]]) -> None:
        if not self.ready_file:
            return
        match = (state or {}).get("match") or {}
        payload = {
            "ready": True,
            "url": f"http://127.0.0.1:{self.listen_port}/",
            "upstream": self.upstream,
            "map": match.get("map", ""),
            "map_zh": map_label(match.get("map", "")),
            "mode": match.get("mode", ""),
            "mode_zh": mode_label(match.get("mode", "")),
            "generation": match.get("generation", 0),
            "timestamp": time.time(),
        }
        try:
            self.ready_file.parent.mkdir(parents=True, exist_ok=True)
            tmp = self.ready_file.with_suffix(".tmp")
            tmp.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
            tmp.replace(self.ready_file)
        except Exception:
            pass

    def _apply_fun_rules_once(self) -> bool:
        """Ensure max tickets (TC300), min respawn (PR25/MD25), min vehicle respawn (VR25),
        no round time limit (RT0), Behemoths ON (BH), Unlimited Magazines ON (UM).
        Called BEFORE startup map switch so ticket count & time limit take full effect immediately!"""
        if self.fun_rules_applied or not self.prefs.get("apply_fun_rules", True):
            return False
        state, token = self.fetch_state()
        if not state or not state.get("match"):
            return False
        match = state["match"]
        settings = match.get("settings")
        if not settings or not isinstance(settings.get("rules"), dict):
            return False

        rules = json.loads(json.dumps(settings["rules"]))
        desired_scales = {"TC": "300", "PR": "25", "MD": "25", "VR": "25", "RT": "0"}
        desired_misc = {"BH": "on", "UM": "on"}
        changed = False

        scales = rules.setdefault("scales", {})
        for prefix, val in desired_scales.items():
            target_key = f"{prefix}{val}"
            existing_keys = [k for k in list(scales.keys()) if k.startswith(prefix) and k[len(prefix):].isdigit()]
            if scales.get(target_key) != "on" or any(k != target_key for k in existing_keys):
                for k in existing_keys:
                    del scales[k]
                scales[target_key] = "on"
                changed = True

        misc = rules.setdefault("misc", {})
        for k, v in desired_misc.items():
            if misc.get(k) != v:
                misc[k] = v
                changed = True

        if not changed:
            self.fun_rules_applied = True
            return False

        payload = json.dumps(
            {
                "name": settings.get("name") or "BF1 Offline",
                "description": settings.get("description") or "",
                "rules": rules,
            },
            ensure_ascii=False,
            separators=(",", ":"),
        )
        ok, res = self.send_command(
            "saveSettings",
            match["generation"],
            match.get("settingsRevision", 1),
            "",
            payload,
            token=token,
        )
        if ok:
            self.fun_rules_applied = True
            self._record_event("已应用爽玩全局规则：兵力 300% · 再部署 25% · 载具重置 25% · 无限时间 · 机械巨兽开")
            return True
        else:
            self.last_error = f"应用爽玩规则失败: {res}"
            return False

    def _handle_startup(self, state: dict[str, Any], token: str) -> None:
        if self._apply_fun_rules_once():
            time.sleep(2.1)
            st0, tok0 = self.fetch_state()
            if st0 and st0.get("match"):
                state, token = st0, tok0

        match = state["match"]
        cur_map, cur_mode = match["map"], match["mode"]
        gen0 = match["generation"]

        if self.prefs.get("random_on_start", True) and not self.no_start_switch:
            start_pair = self.draw_random_pair(avoid_map=cur_map)
            ok, _ = self.push_rotation(state, token, start_pair, "启动随机开局")
            if ok and start_pair != (cur_map, cur_mode):
                time.sleep(2.1)
                st_mid, tok_mid = self.fetch_state()
                if st_mid and st_mid.get("match"):
                    m_mid = st_mid["match"]
                    ok_sw, res_sw = self.send_command(
                        "chooseLevel",
                        m_mid["generation"],
                        m_mid["rotationRevision"],
                        "",
                        1,
                        token=tok_mid,
                    )
                    if ok_sw:
                        self._record_event(
                            f"启动切入随机开局图：{map_label(start_pair[0])} / {mode_label(start_pair[1])}，等待地图加载..."
                        )
                        # Wait up to 18s for generation to bump
                        for _ in range(36):
                            if self.stop_event.is_set():
                                return
                            time.sleep(0.5)
                            st_new, tok_new = self.fetch_state()
                            if st_new and st_new.get("match") and st_new["match"]["generation"] != gen0:
                                state, token = st_new, tok_new
                                match = state["match"]
                                time.sleep(2.1)
                                next_after = self.draw_random_pair(avoid_map=match["map"])
                                self.push_rotation(state, token, next_after, "开局随机轮换就绪")
                                break
                    else:
                        self.last_error = f"启动随机切图失败: {res_sw}"
        else:
            next_pair = self.draw_random_pair(avoid_map=cur_map)
            self.push_rotation(state, token, next_pair, "初始化全图全模式轮换")

        time.sleep(2.1)
        self._apply_config_bots_once()
        st_final, _ = self.fetch_state()
        if st_final and st_final.get("match"):
            self.last_generation = st_final["match"]["generation"]
            self.last_applied_rev = st_final["match"]["rotationRevision"]
        self.startup_done = True
        self._write_ready_file(st_final or state)

    def monitor_loop(self) -> None:
        idle_miss = 0
        while not self.stop_event.is_set():
            if self.server_pid > 0 and not is_pid_alive(self.server_pid):
                self._record_event(f"检测到独立服 PID={self.server_pid} 已退出，随机轮换守护自动关闭。")
                self.stop_event.set()
                break

            with self.lock:
                state, token = self.fetch_state(timeout=3.5)
                if not state:
                    idle_miss += 1
                    if self.startup_done and self.server_pid == 0 and idle_miss >= 40:
                        pass
                else:
                    idle_miss = 0
                    match = state.get("match")
                    if match:
                        if not self.startup_done:
                            self._handle_startup(state, token)
                        else:
                            gen = match["generation"]
                            rev = match["rotationRevision"]
                            if self.last_generation is not None and gen != self.last_generation:
                                # Match transitioned!
                                self.last_generation = gen
                                self.native_override_gen = None
                                if self.pinned_next:
                                    # Clear manual pin once consumed on transition
                                    self._record_event(
                                        f"已进入新回合：{map_label(match['map'])} / {mode_label(match['mode'])}（解除上一局手动锁定）"
                                    )
                                    self.pinned_next = None
                                else:
                                    self._record_event(
                                        f"已进入新回合：{map_label(match['map'])} / {mode_label(match['mode'])}"
                                    )
                                if self.prefs.get("random_enabled", True):
                                    next_pair = self.draw_random_pair(avoid_map=match["map"])
                                    self.push_rotation(state, token, next_pair, "自动洗牌下一局")
                            elif (
                                self.last_applied_rev is not None
                                and rev != self.last_applied_rev
                                and self.native_override_gen != gen
                            ):
                                # User manually edited rotation inside native UI; respect it for this round
                                self.last_applied_rev = rev
                                self.native_override_gen = gen
                                self._record_event("检测到你在原生面板修改了轮换列表，本局保留你的手动编辑")

            self.stop_event.wait(1.5)

    # ---- Web UI API handlers ----
    def get_ui_status(self) -> dict[str, Any]:
        with self.lock:
            st = self.last_state or {}
            match = st.get("match")
            rot = (match or {}).get("rotation") or []
            next_entry = None
            if rot:
                cur_idx = next((i for i, r in enumerate(rot) if r.get("current")), -1)
                if cur_idx >= 0 and len(rot) > 1:
                    next_entry = rot[(cur_idx + 1) % len(rot)]
                elif rot:
                    next_entry = rot[0]
            pool = self.valid_pool()
            distinct_maps = len({m for m, _ in pool})
            return {
                "prefs": self.prefs,
                "pinned_next": self.pinned_next,
                "catalog": self.catalog,
                "pool_combos": len(pool),
                "pool_maps": distinct_maps,
                "startup_done": self.startup_done,
                "native_override": (match is not None and self.native_override_gen == match.get("generation")),
                "current": {"map": match["map"], "mode": match["mode"]} if match else None,
                "next": {"map": next_entry["map"], "mode": next_entry["mode"]} if next_entry else None,
                "last_action": self.last_action_msg,
                "last_error": self.last_error,
                "history": self.recent_history[:6],
                "map_labels": MAP_LABELS_ZH,
                "mode_labels": MODE_LABELS_ZH,
            }

    def api_set_next(self, map_name: str, mode_name: str) -> tuple[bool, str]:
        with self.lock:
            state, token = self.fetch_state()
            if not state or not state.get("match"):
                return False, "独立服尚未进入对局"
            if not self.is_valid_pair(map_name, mode_name):
                return False, f"该地图不支持模式 {mode_label(mode_name)}"
            self.pinned_next = {"map": map_name, "mode": mode_name}
            ok, res = self.push_rotation(state, token, (map_name, mode_name), "手动指定下一张")
            if ok:
                return True, f"已锁定下一张：{map_label(map_name)} · {mode_label(mode_name)}（打完本局自动切换）"
            self.pinned_next = None
            return False, f"设置失败：{res}"

    def api_clear_pin(self) -> tuple[bool, str]:
        with self.lock:
            self.pinned_next = None
            state, token = self.fetch_state()
            if state and state.get("match") and self.prefs.get("random_enabled", True):
                next_pair = self.draw_random_pair(avoid_map=state["match"]["map"])
                ok, res = self.push_rotation(state, token, next_pair, "取消手动锁定，恢复随机")
                if ok:
                    return True, f"已恢复随机，下一张：{map_label(next_pair[0])} · {mode_label(next_pair[1])}"
                return False, f"恢复随机失败：{res}"
            return True, "已取消手动锁定"

    def api_reroll(self) -> tuple[bool, str]:
        with self.lock:
            state, token = self.fetch_state()
            if not state or not state.get("match"):
                return False, "独立服尚未进入对局"
            match = state["match"]
            prev_next = None
            rot = match.get("rotation") or []
            if len(rot) > 1:
                prev_next = (rot[1]["map"], rot[1]["mode"])
            self.pinned_next = None
            next_pair = self.draw_random_pair(avoid_map=match["map"], avoid_pair=prev_next)
            ok, res = self.push_rotation(state, token, next_pair, "重抽下一张随机图")
            if ok:
                return True, f"已重抽下一张：{map_label(next_pair[0])} · {mode_label(next_pair[1])}"
            return False, f"重抽失败：{res}"

    def api_random_now(self) -> tuple[bool, str]:
        with self.lock:
            state, _ = self.fetch_state()
            if not state or not state.get("match"):
                return False, "独立服尚未进入对局"
            cur_map = state["match"]["map"]
            target = self.draw_random_pair(avoid_map=cur_map)
        return self.switch_to_pair(target[0], target[1], "立即随机切图")

    def api_update_config(self, body: dict[str, Any]) -> tuple[bool, str]:
        with self.lock:
            changed_modes = False
            for key in ("random_enabled", "random_on_start", "avoid_repeat_map", "apply_config_bot_count", "apply_fun_rules"):
                if key in body:
                    self.prefs[key] = bool(body[key])
            if "enabled_modes" in body and isinstance(body["enabled_modes"], list):
                modes = [m for m in body["enabled_modes"] if m in DEFAULT_MODES]
                if not modes:
                    return False, "至少需要保留 1 种游戏模式"
                if set(modes) != set(self.prefs.get("enabled_modes", [])):
                    self.prefs["enabled_modes"] = modes
                    self.bag.clear()
                    changed_modes = True
            self._save_prefs()

            if changed_modes and not self.pinned_next:
                state, token = self.fetch_state()
                if state and state.get("match"):
                    next_pair = self.draw_random_pair(avoid_map=state["match"]["map"])
                    self.push_rotation(state, token, next_pair, "模式池已更新，重洗轮换")
            return True, "随机轮换配置已保存"


INJECTED_CSS = """
<style id="randStyle">
#randCard .badge{display:inline-flex;align-items:center;gap:6px;padding:3px 9px;border-radius:999px;font-size:12px;font-weight:600;background:#232b22;color:var(--accent);border:1px solid #3d5232}
#randCard .badge.pinned{background:#2d2618;color:#ffd36e;border-color:#695226}
#randCard .badge.off{background:#25292d;color:var(--dim);border-color:var(--line)}
#randCard .r-block{margin-top:12px;padding-top:12px;border-top:1px solid #262c31}
#randCard .r-grid{display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-top:8px}
#randCard .r-selects{display:grid;grid-template-columns:1.25fr 1fr;gap:8px;margin-top:8px}
#randCard .r-selects select{width:100%;min-width:0}
#randCard .r-modes{display:flex;flex-wrap:wrap;gap:6px;margin-top:8px}
#randCard .r-chip{min-height:28px;padding:3px 10px;font-size:12px;border-radius:999px;background:#15191d;border:1px solid var(--line);color:var(--dim)}
#randCard .r-chip.on{background:#24301f;border-color:#5a7a3e;color:var(--accent)}
#randCard .r-pinbar{margin-top:8px;padding:8px 10px;border-radius:6px;background:#262115;border:1px solid #5c4921;color:#ffd980;font-size:12px;display:flex;align-items:center;justify-content:space-between;gap:8px}
#randCard .r-checks{display:flex;flex-wrap:wrap;gap:14px;margin-top:8px;font-size:13px}
#randCard .r-checks label{display:inline-flex;align-items:center;gap:6px;cursor:pointer;color:var(--ink)}
#randCard .r-checks input{min-height:auto;width:15px;height:15px;padding:0;accent-color:var(--accent)}
#randCard .r-note{margin-top:8px;font-size:12px;color:var(--dim)}
</style>
"""

INJECTED_CARD_HTML = """
    <section class="card pad" id="randCard">
      <div class="spread heading">
        <h2 class="row"><svg class="icon" style="color:var(--accent)"><use href="#map"/></svg><span>全图随机轮换</span></h2>
        <span class="badge" id="randBadge">加载中...</span>
      </div>
      <div class="muted" id="randSummary">正在读取本地版支持的全地图与全模式目录...</div>
      <div class="r-checks">
        <label><input type="checkbox" id="randEnable" checked>每局自动随机切图</label>
        <label><input type="checkbox" id="randOnStart" checked>每次启动随机开局</label>
      </div>
      <div class="r-block">
        <div class="spread"><strong style="font-size:13px">手动指定下一张地图与模式</strong><small class="muted">全 32 图任选</small></div>
        <div class="r-selects">
          <select id="randMapSel" aria-label="选择地图"></select>
          <select id="randModeSel" aria-label="选择模式"></select>
        </div>
        <div class="r-grid">
          <button type="button" class="primary" id="randSetNext">设为下一张</button>
          <button type="button" id="randSwitchNow">立即切换</button>
        </div>
        <div class="r-pinbar" id="randPinBar" hidden>
          <span id="randPinText"></span>
          <button type="button" id="randClearPin" style="min-height:26px;padding:2px 8px;font-size:12px">取消锁定</button>
        </div>
      </div>
      <div class="r-block">
        <div class="spread"><strong style="font-size:13px">随机快捷操作</strong><small class="muted" id="randPoolInfo"></small></div>
        <div class="r-grid">
          <button type="button" id="randReroll">重抽下一张</button>
          <button type="button" id="randNow">立即随机切图</button>
        </div>
        <div class="r-modes" id="randModes"></div>
        <div class="r-note" id="randNote">提示：点「设为下一张」不会打断本局，打完自动切过去并在之后恢复随机。</div>
      </div>
    </section>
"""

INJECTED_JS = """
<script id="randScript">
(function(){
  const $r = id => document.getElementById(id);
  let rStatus = null, rBusy = false, catalogKey = '';

  function showMsg(msg, isErr){
    if (typeof toast === 'function') toast(msg, !!isErr);
    else if ($r('randNote')) $r('randNote').textContent = msg;
  }

  function populateModesForSelectedMap(preserveMode){
    if (!rStatus || !rStatus.catalog) return;
    const mapCode = $r('randMapSel').value;
    const entry = rStatus.catalog.find(c => c.map === mapCode);
    const modes = entry ? entry.modes : [];
    const sel = $r('randModeSel');
    const prev = preserveMode || sel.value;
    sel.replaceChildren(...modes.map(m => new Option((rStatus.mode_labels[m] || m) + ' · ' + m, m)));
    if (modes.includes(prev)) sel.value = prev;
  }

  function renderRand(st){
    rStatus = st;
    const badge = $r('randBadge');
    if (st.pinned_next){
      badge.textContent = '已锁定手动下一张';
      badge.className = 'badge pinned';
    } else if (st.prefs && st.prefs.random_enabled){
      badge.textContent = '自动随机中';
      badge.className = 'badge';
    } else {
      badge.textContent = '随机已暂停';
      badge.className = 'badge off';
    }

    const nextTxt = st.next
      ? ((st.map_labels[st.next.map] || st.next.map) + ' · ' + (st.mode_labels[st.next.mode] || st.next.mode))
      : '等待对局就绪';
    $r('randSummary').textContent = '下一张：' + nextTxt;
    $r('randPoolInfo').textContent = st.pool_maps + ' 图 · ' + st.pool_combos + ' 组合';
    $r('randEnable').checked = !!(st.prefs && st.prefs.random_enabled);
    $r('randOnStart').checked = !!(st.prefs && st.prefs.random_on_start);

    if (st.pinned_next){
      $r('randPinBar').hidden = false;
      $r('randPinText').textContent = '已锁定下一张：' + (st.map_labels[st.pinned_next.map] || st.pinned_next.map) + ' · ' + (st.mode_labels[st.pinned_next.mode] || st.pinned_next.mode);
    } else {
      $r('randPinBar').hidden = true;
    }

    // Populate 32-map dropdown once when catalog loads
    const cKey = (st.catalog || []).map(c => c.map + ':' + c.modes.join(',')).join('|');
    if (cKey && cKey !== catalogKey){
      catalogKey = cKey;
      const sel = $r('randMapSel');
      const curVal = sel.value;
      sel.replaceChildren(...st.catalog.map(c => {
        const label = (st.map_labels[c.map] || c.map) + ' (' + c.modes.length + '模式) · ' + c.map;
        return new Option(label, c.map);
      }));
      if (curVal && st.catalog.some(c => c.map === curVal)) sel.value = curVal;
      else if (st.next && st.catalog.some(c => c.map === st.next.map)) sel.value = st.next.map;
      populateModesForSelectedMap(st.next ? st.next.mode : '');
    }

    // Mode filter chips
    const allModes = ['Conquest0','Breakthrough0','TeamDeathMatch0','Domination0','Rush0','AirAssault0'];
    const enabled = new Set((st.prefs && st.prefs.enabled_modes) || allModes);
    const box = $r('randModes');
    box.replaceChildren(...allModes.map(m => {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'r-chip' + (enabled.has(m) ? ' on' : '');
      b.textContent = (enabled.has(m) ? '✓ ' : '') + (st.mode_labels[m] || m);
      b.onclick = () => {
        const nextSet = new Set(enabled);
        if (nextSet.has(m)) nextSet.delete(m); else nextSet.add(m);
        if (nextSet.size === 0){ showMsg('至少保留 1 种模式', true); return; }
        postRand('/_rand/config', { enabled_modes: Array.from(nextSet) });
      };
      return b;
    }));

    if (st.last_action) $r('randNote').textContent = '最近操作：' + st.last_action;
  }

  async function pollRand(){
    try {
      const res = await fetch('/_rand/status', { cache: 'no-store' });
      if (res.ok) renderRand(await res.json());
    } catch {}
  }

  async function postRand(path, body){
    if (rBusy) return;
    rBusy = true;
    for (const id of ['randSetNext','randSwitchNow','randReroll','randNow','randClearPin']) {
      if ($r(id)) $r(id).disabled = true;
    }
    try {
      const res = await fetch(path, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body || {})
      });
      const data = await res.json();
      showMsg(data.message || (data.ok ? '已完成' : '操作失败'), !data.ok);
      if (data.status) renderRand(data.status);
      if (typeof refresh === 'function') refresh();
    } catch (e) {
      showMsg('请求失败，请检查随机轮换服务', true);
    } finally {
      rBusy = false;
      for (const id of ['randSetNext','randSwitchNow','randReroll','randNow','randClearPin']) {
        if ($r(id)) $r(id).disabled = false;
      }
    }
  }

  $r('randMapSel').onchange = () => populateModesForSelectedMap('');
  $r('randEnable').onchange = () => postRand('/_rand/config', { random_enabled: $r('randEnable').checked });
  $r('randOnStart').onchange = () => postRand('/_rand/config', { random_on_start: $r('randOnStart').checked });
  $r('randSetNext').onclick = () => postRand('/_rand/set_next', { map: $r('randMapSel').value, mode: $r('randModeSel').value });
  $r('randSwitchNow').onclick = () => postRand('/_rand/switch_now', { map: $r('randMapSel').value, mode: $r('randModeSel').value });
  $r('randClearPin').onclick = () => postRand('/_rand/clear_pin', {});
  $r('randReroll').onclick = () => postRand('/_rand/reroll', {});
  $r('randNow').onclick = () => postRand('/_rand/random_now', {});

  pollRand();
  setInterval(pollRand, 2500);
})();
</script>
"""


def inject_panel_html(raw_html: str, listen_port: int) -> str:
    html = raw_html.replace(
        '<span class="muted num">127.0.0.1:10721</span>',
        f'<span class="muted num">127.0.0.1:{listen_port} · 随机轮换版</span>',
        1,
    )
    if "</style>" in html:
        html = html.replace("</style>", "</style>" + INJECTED_CSS, 1)
    else:
        html = INJECTED_CSS + html

    anchor = '<section class="card pad">\n      <div class="spread heading"><h2 class="row"><svg class="icon"><use href="#map"/></svg><span data-text="rotation"></span>'
    anchor_crlf = anchor.replace("\n", "\r\n")
    if anchor in html:
        html = html.replace(anchor, INJECTED_CARD_HTML + "\n    " + anchor, 1)
    elif anchor_crlf in html:
        html = html.replace(anchor_crlf, INJECTED_CARD_HTML + "\r\n    " + anchor_crlf, 1)
    else:
        html = html.replace("</aside>", INJECTED_CARD_HTML + "\n  </aside>", 1)

    if "</script>" in html:
        idx = html.rfind("</script>")
        html = html[: idx + len("</script>")] + "\n" + INJECTED_JS + html[idx + len("</script>") :]
    else:
        html += "\n" + INJECTED_JS
    return html


class ThreadingHTTPServer(socketserver.ThreadingMixIn, http.server.HTTPServer):
    daemon_threads = True
    allow_reuse_address = True


def make_handler(ctrl: RotationController):
    class ProxyHandler(http.server.BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:
            return

        def _send_json(self, obj: Any, code: int = 200) -> None:
            body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def _read_json_body(self) -> dict[str, Any]:
            clen = int(self.headers.get("Content-Length", "0") or "0")
            if clen <= 0:
                return {}
            raw = self.rfile.read(clen)
            try:
                val = json.loads(raw.decode("utf-8"))
                return val if isinstance(val, dict) else {}
            except Exception:
                return {}

        def _proxy_upstream(self, method: str) -> None:
            clen = int(self.headers.get("Content-Length", "0") or "0")
            body = self.rfile.read(clen) if clen > 0 else None
            fwd_headers: dict[str, str] = {}
            panel_hdr = self.headers.get("X-BF1-Panel")
            if panel_hdr:
                fwd_headers["X-BF1-Panel"] = panel_hdr
            ctype_in = self.headers.get("Content-Type")
            if ctype_in:
                fwd_headers["Content-Type"] = ctype_in
            accept_in = self.headers.get("Accept")
            if accept_in:
                fwd_headers["Accept"] = accept_in
            if method == "POST":
                fwd_headers["Origin"] = ctrl.upstream_origin
                fwd_headers["Referer"] = ctrl.upstream_origin + "/"
            try:
                status, hdrs, raw = ctrl.raw_upstream_request(method, self.path, body=body, extra_headers=fwd_headers, timeout=6.0)
                ctype = hdrs.get("content-type", "application/octet-stream")
                panel_tok = hdrs.get("x-bf1-panel")
                if method == "GET" and status == 200 and self.path in ("/", "/index.html"):
                    text = inject_panel_html(raw.decode("utf-8", errors="replace"), ctrl.listen_port)
                    raw = text.encode("utf-8")
                    ctype = "text/html; charset=utf-8"
                self.send_response(status)
                self.send_header("Content-Type", ctype)
                self.send_header("Cache-Control", "no-store")
                if panel_tok:
                    self.send_header("X-BF1-Panel", panel_tok)
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)
            except Exception as exc:
                msg = f"上游 BF1 管理面板 ({ctrl.upstream}) 暂不可达：{exc}".encode("utf-8")
                self.send_response(502)
                self.send_header("Content-Type", "text/plain; charset=utf-8")
                self.send_header("Content-Length", str(len(msg)))
                self.end_headers()
                self.wfile.write(msg)

        def do_GET(self) -> None:
            if self.path == "/_rand/status":
                self._send_json(ctrl.get_ui_status())
                return
            self._proxy_upstream("GET")

        def do_POST(self) -> None:
            if self.path == "/_rand/set_next":
                b = self._read_json_body()
                ok, msg = ctrl.api_set_next(str(b.get("map", "")), str(b.get("mode", "")))
                self._send_json({"ok": ok, "message": msg, "status": ctrl.get_ui_status()})
                return
            if self.path == "/_rand/switch_now":
                b = self._read_json_body()
                ok, msg = ctrl.switch_to_pair(str(b.get("map", "")), str(b.get("mode", "")), "手动立即切换")
                self._send_json({"ok": ok, "message": msg, "status": ctrl.get_ui_status()})
                return
            if self.path == "/_rand/clear_pin":
                ok, msg = ctrl.api_clear_pin()
                self._send_json({"ok": ok, "message": msg, "status": ctrl.get_ui_status()})
                return
            if self.path == "/_rand/reroll":
                ok, msg = ctrl.api_reroll()
                self._send_json({"ok": ok, "message": msg, "status": ctrl.get_ui_status()})
                return
            if self.path == "/_rand/random_now":
                ok, msg = ctrl.api_random_now()
                self._send_json({"ok": ok, "message": msg, "status": ctrl.get_ui_status()})
                return
            if self.path == "/_rand/config":
                b = self._read_json_body()
                ok, msg = ctrl.api_update_config(b)
                self._send_json({"ok": ok, "message": msg, "status": ctrl.get_ui_status()})
                return
            self._proxy_upstream("POST")

    return ProxyHandler


def main() -> int:
    parser = argparse.ArgumentParser(description="BF1BOT v0.5.1 全地图全模式随机轮换守护与增强 Web 面板")
    parser.add_argument("--upstream", default="http://127.0.0.1:10721", help="原生 BF1 管理面板地址")
    parser.add_argument("--host", default="127.0.0.1", help="增强面板监听地址")
    parser.add_argument("--port", type=int, default=10722, help="增强面板监听端口")
    parser.add_argument(
        "--prefs",
        default=str(Path(__file__).resolve().parent / "random_rotation_prefs.json"),
        help="偏好配置文件路径",
    )
    parser.add_argument(
        "--config",
        default=r"E:\SteamLibrary\steamapps\common\Battlefield 1\config.txt",
        help="游戏目录 config.txt 路径（用于同步默认人机数）",
    )
    parser.add_argument("--server-pid", type=int, default=0, help="绑定独立服 PID，关服时自动退出")
    parser.add_argument("--ready-file", default="", help="启动随机切换完成后写入的就绪标记文件")
    parser.add_argument("--no-start-switch", action="store_true", help="启动时不切开局图，仅维护后续随机轮换")
    args = parser.parse_args()

    ctrl = RotationController(
        upstream=args.upstream,
        prefs_path=Path(args.prefs),
        config_path=Path(args.config) if args.config else None,
        listen_port=args.port,
        server_pid=args.server_pid,
        ready_file=Path(args.ready_file) if args.ready_file else None,
        no_start_switch=args.no_start_switch,
    )

    server = ThreadingHTTPServer((args.host, args.port), make_handler(ctrl))
    server.timeout = 1.0
    monitor_thread = threading.Thread(target=ctrl.monitor_loop, daemon=True)
    monitor_thread.start()

    print(f"[BF1 Random Rotation] 增强管理面板已启动：http://{args.host}:{args.port}/ (代理 {args.upstream})", flush=True)
    try:
        while not ctrl.stop_event.is_set():
            server.handle_request()
    except KeyboardInterrupt:
        pass
    finally:
        ctrl.stop_event.set()
        server.server_close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
