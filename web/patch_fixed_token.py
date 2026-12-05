#!/usr/bin/env python3
"""让 ws-scrcpy-web 的 ws_scrcpy_token 可固定（供 run.sh 的 WS_SCRCPY_TOKEN 使用）。

背景：dist/index.js 里 `let Z=null;function q(){...randomBytes(32)...}` 让 app 令牌每个进程
都换一次，浏览器拿着旧 cookie 会全 403（表现为：设备列表空、快速扫描"连接丢失"）。
这个脚本把它改成优先读 process.env.WS_SCRCPY_TOKEN。

**每次 `npm run build` 之后都要重跑一次**（构建会覆盖 dist）。
用法：python3 web/patch_fixed_token.py
"""
import sys
from pathlib import Path

DIST = Path(__file__).resolve().parent / "ws-scrcpy" / "dist" / "index.js"
OLD = 'let Z=null;function q(){return null===Z&&(Z=(0,z.randomBytes)(32).toString("hex")),Z}'
NEW = 'let Z=process.env.WS_SCRCPY_TOKEN||null;function q(){return null===Z&&(Z=(0,z.randomBytes)(32).toString("hex")),Z}'

if not DIST.exists():
    sys.exit(f"没找到 {DIST}（先构建）")
s = DIST.read_text(encoding="utf-8")
if NEW in s:
    print("已经是打过补丁的版本，跳过")
    sys.exit(0)
if s.count(OLD) != 1:
    sys.exit(f"匹配到 {s.count(OLD)} 处，构建产物结构变了，手工看一下再改")
DIST.write_text(s.replace(OLD, NEW), encoding="utf-8")
print(f"已打补丁：{DIST}")
