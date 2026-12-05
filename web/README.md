# 一条命令，把安卓机搬进 iPhone

桌面端靠 scrcpy 原生窗口；**苹果这边不装 App**，走网页端。这个文件夹就是"把它跑起来"的那部分：

```
web/run.sh setup    # 拉 ws-scrcpy、构建、生成自签证书、生成访问令牌
web/run.sh start    # 起两个进程：ws-scrcpy(127.0.0.1:8000) + HTTPS 门(:9443)
web/run.sh url      # 打印 iPhone 该打开的地址和令牌
```

跑完在 iPhone Safari 打开 `https://<你的内网IP>:9443/`，输令牌，选设备，点「视频」，触摸就能操作安卓机。

## 为什么还要一道 HTTPS 门

不是多此一举，是两件必须的事：

1. **Safari 只在安全上下文里开放 WebCodecs**。用 `http://` 打开，你会看到设备列表正常、画面一片黑——这是最多人踩的坑。
2. **网页端一旦暴露在局域网，任何能访问的人都能操作你的手机**。所以 `gate.js` 在最前面挡一道：没有令牌连登录页都过不去，WebSocket 升级同样校验。

`gate.js` 只用 Node 标准库，零依赖，约 170 行：HTTPS 终结 → 校验令牌（`?token=` / Cookie / 表单登录）→ 反代到 ws-scrcpy，`Upgrade` 请求用裸 socket 透传。

## 安装

前置：

- 一台**常开**的机器（NAS、小主机、树莓派、Mac 都行）
- **Node.js 24+**（`ws-scrcpy-web` v0.5.13 的 `engines` 就是 `>=24`，启动时要 `node:sqlite`；Node 20 会直接 `ERR_UNKNOWN_BUILTIN_MODULE`）
- `git`、`openssl`、`python3`、**C++ 构建工具链**（node-pty 没预编译包就现场编译）
  - Debian/Ubuntu/飞牛：`apt-get install -y build-essential python3`
  - Alpine：`apk add build-base python3`
  - macOS：`xcode-select --install`
- 安卓机 USB 插在这台机器上（**USB 调试**授权过），或者同一局域网里开着**无线调试**

```bash
cd web
./run.sh setup      # 第一次：克隆 ws-scrcpy-web(fork v0.5.13) + overlay + npm install + 构建
./run.sh start
./run.sh url        # 打印带令牌的地址
```

`setup` 会做这些事（顺序即修复顺序，别跳）：

| 步骤 | 说明 |
|---|---|
| clone `bilbospocketses/ws-scrcpy-web` **v0.5.13** | **不是**上游 `NetrisTV/ws-scrcpy`。装错仓库界面就是裸的 Device Tracker，没有工具栏/横屏/安全区 |
| `./overlay/apply.sh` | 覆盖定制前端（工具栏、横屏、截图、UHID 键盘-only 等） |
| `npm install` + `npm rebuild node-pty` | 缺 g++ 会失败 |
| `npm run build`（带 `SWC_NATIVE_BINDING_CACHE`） | `@swc/core` 要求缓存目录的祖先不能被组内他人写，否则 `Failed to load native binding` |
| `neutralize_velopack` | 原生模块要 GLIBC 2.39，Debian 12 是 2.36 → 换成空实现（只影响自动更新） |
| `patch_fixed_token.py` | 把 app 令牌钉成 `.env` 里的 `GATE_TOKEN`，否则**每次重启浏览器都要重拿 cookie** |
| `seed_app_state`（`start` 时） | 在 `~/.local/share/WsScrcpyWeb/` 写 `config.json`（`firstRunComplete:true`）并放入 adb / scrcpy-server，首启不弹向导、不联网下载 |

产物：`web/ws-scrcpy/`（前端源码与 dist）、`web/certs/`（自签证书，SAN 自动带本机 IP）、`web/.env`（端口 + `GATE_TOKEN`）、`web/logs/`。

### 一次成就别踩这些（全部真实踩过）

| 现象 | 原因 | 处理 |
|---|---|---|
| 界面是裸的 Device Tracker | clone 了上游 `NetrisTV/ws-scrcpy` | 换 fork v0.5.13 + overlay |
| 首启弹「install for all users?」→ 403 | 装 `/opt`+systemd 要 sudo，浏览器写不进 `firstRunComplete` | 由 `seed_app_state` 预写 `config.json` |
| 设备列表空白、扫描「connection lost」 | 门的 `Host`/`Origin` 与上游不同源，app 判 `cross-origin`/`DNS rebinding` 关掉 WS | `gate.js` 转发时改写 `host`、`origin`（HTTP + upgrade 两条路） |
| 重启后所有接口 403 | app 令牌是进程内随机值 | `patch_fixed_token.py` + `WS_SCRCPY_TOKEN=$GATE_TOKEN` |
| 点画面出现黑鼠标指针 | UHID 同时造了虚拟鼠标 | `toggleUhid` 只挂 UHID 键盘（中文输入法仍可用），触摸走正常注入 |
| 豆包/liveview 也要 Chrome | 别为投屏再装一份 Chromium | 共用机器上已有的那份 |

## 让 ws-scrcpy 看见手机

网页端只是"看"，它得先能通过 adb 摸到手机：

```bash
adb connect 手机IP:5555      # 端口以手机「无线调试」页显示的为准
adb devices                  # 状态要是 device
```

想固定端口：先 USB 连一次，跑 `adb tcpip 5555`，之后就一直用 5555。

## iOS 上的两个必做项

1. **信任自签证书**：设置 → 通用 → 关于本机 → 证书信任设置 → 打开对应开关。不点的话 Safari 要么报证书错误，要么画面黑。
2. **点一下页面再出声**：iOS 不允许自动播放，音频要你先交互。

## 想更好用：投屏增强补丁（可选）

原生 ws-scrcpy 的参数是按「桌面浏览器调试」定的，当 iPhone 日常入口会缺几样东西。`web/overlay/` 里是我在真机上逐个改好的版本，覆盖到源码重新构建即可：

```bash
./web/overlay/apply.sh ./web/ws-scrcpy   # 覆盖补丁文件（会自动核对基线版本）
cd web/ws-scrcpy && npm run build        # 重新构建
```

它补的是这些（细节和根因见 `web/overlay/README.md`）：

- **码率拉满**：服务端原来只会往下压客户端传的码率，现在按机型/入口强制拉满（实测 12M → 20M）
- **掉线自愈**：手机睡一会儿无线调试就断，开流前自动 `devices → connect → mdns` 三连，不用你再回去点
- **切后台恢复**：iOS 挂后台会悄悄掐死 WebSocket（`readyState` 还骗你说 `OPEN`），回来后静默重连，不弹错误框
- **声音**：iOS 手势时机不对导致音频上下文没解锁 → 常驻监听 + 兜底按钮；音频队列原来无上限，积压 2 秒永不消化 → 改成超了就从队头丢，实测延迟 145~185ms
- **真全屏**：PWA manifest + 图标，加到主屏后没有地址栏；画布按手机真实比例重钉，不再被写死的 padding 挤小
- **两套布局**：电脑上是「宽度 = 画面 + 工具栏」、靠左排，窗口大画面就大、小了等比缩；手机上整屏铺满、工具栏滑出隐藏，并按 `env(safe-area-inset-*)` 让开 iPhone 的圆角和 home indicator
- **横屏游戏**：手机上画面**转 90° 铺满整屏**——大小跟竖屏时一样，只是内容横过来（歪头看），工具栏移到**画面下方**（竖着拿手机时就是屏幕左侧那一列，宽 46px），**图标跟着画面转 90°**（朝画面方向的上，把手机横过来看才是正的），默认收起，点左侧小把手才滑出来；电脑上不转，工具栏横排到画面正下方。`localStorage['x-ui-rot']='0'` 可以关掉手机端的自动旋转
- **工具栏**：一屏 13 个按钮，最上面四个是 全屏 / 收起工具栏 / 关闭会话 / 截图，其余是原生的电源、音量±、返回、主页、最近任务、键盘、画质统计、重连（Touch mode、UHID 键鼠、两个剪贴板搬运按 `title` 选择器藏掉了）。**点哪个用哪个，点工具栏以外任意位置自动收起**
- **点工具没反应、一点就收起**：这是两个坑同时存在才有的现象。① 收起用的遮罩必须和工具栏**同一父级**（`.device-view`），挂在 dialog 上层时 z-index 比不过，点击全被遮罩吃掉；② ws-scrcpy 的 `InteractionHandler` 把触摸监听到 `document.body` 上并 `preventDefault()`，浏览器就不合成 `click` 了——要在工具栏容器**冒泡阶段** `stopPropagation` 掉指针事件（不能用 capture，会把按钮自己一起挡住）
- **截图直接进手机相册**：网页模式没有 scrcpy 控制通道，原生截图键发不出去。补丁把那个键换成 `POST /x/screenshot`，由 `web/gate.js` 用 adb `screencap` 落盘到 `DCIM/Screenshots/` 并通知相册
- **证书**：`web/overlay/certs/gen.sh` 重签脚本，叶证书 397 天 + `serverAuth`（iOS 只认 ≤825 天）

> 补丁基线是 `bilbospocketses/ws-scrcpy-web` **v0.5.13**。上游 NetrisTV/ws-scrcpy 结构不同，别直接套。

## 自启动（可选）

```bash
# crontab -e
@reboot cd /path/to/scrcpy-companion/web && ./run.sh start
```

或者用 systemd / 飞牛的定时任务，随便哪种，`run.sh start` 本身是幂等的（已经在跑就跳过）。

## 排障

| 现象 | 处理 |
|---|---|
| 页面开了，画面全黑 | 你是不是用 http 打开的？必须 https |
| `Device list` 空 | 服务器没 `adb connect`，或手机没点「允许调试」 |
| 打不开 9443 | `./run.sh status`，再看 `logs/gate.log` |
| 昨天能用今天不行 | 无线调试端口变了，重新 `adb connect`（或固定 5555） |
| WebSocket 一直重连 | 反代/防火墙没放行 Upgrade 头；本项目自带的 gate 已处理，别再套一层 Nginx |
| iPhone 报证书错误 / 勾了信任还是报 | 证书是旧参数签的（3650 天、没写 serverAuth）。删掉 `web/certs/` 再 `./run.sh start`，会按新参数重签 |
| 手机烫 | 网页端是持续编码，正常。插电 + 通风 |
| 画面糊 / 只有 12M | 用了上游原版：服务端只会压码率不会抬，套 `web/overlay/` 补丁 |
| 声音比画面慢 1~2 秒 | 音频队列积压没上限，套 `web/overlay/` 的 `PcmWorklet`（超限从队头丢） |
| 切后台回来一直转圈 | iOS 掐死 socket 但 `readyState` 仍报 `OPEN`，需要补丁里的静默自愈 |
| 横屏游戏在竖屏里只占中间一条 | 套补丁后桌面端工具栏横排到画面下方；想要「把头歪 90°」的旧行为，`localStorage.rot='1'` |
| 点截图键没反应 | 网页模式截不了 scrcpy 控制通道的图：套补丁 + `gate.js` 的 `/x/screenshot`（需要本机 `adb` 在 PATH 里，或设 `ADB_BIN`） |
