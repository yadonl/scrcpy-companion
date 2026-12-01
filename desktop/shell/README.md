# 桌面贴边小壳（WebView2）· MoonCast

用 WebView2 单独开一个窗口跑网页投屏，**绕开 Chromium 桌面窗口的最小宽度限制**，让窗口严丝合缝贴着手机画面——右边不留死边。

## 什么时候需要它

- 用 Chrome / Edge 直接开投屏页（`--app` 或装成 PWA）时，窗口**最小宽度是 500 CSS px**（[chromium#41477892](https://issues.chromium.org/issues/41477892)），拖到这儿就拖不动了。
- 笔记本 125% 缩放（DPI=120）时，这个下限 = **625 物理像素**；而 1072×2400 的手机流按窗口高度撑满只需要约 435 物理像素宽 → 窗口永远比画面宽，右边留一条，还会把底页（设备列表、管理员提示）透出来。
  把屏幕缩放到 100% 也没用：**500 CSS px 是硬下限，不是缩放问题**。
- 本壳的宿主窗口由我们自己创建，`MinimumSize` 想设多小设多小 → **窗口比例可以完全等于视频比例**。

## 怎么工作（v3/v4）

1. 每 400ms 轮询页面里有没有 `canvas.video-layer`，并给 `<html>` 打上 `mc-bleed` 类、注入一段 CSS：
   对话框贴满视口、`display:none` 掉 `.modal-header`、画面 `100vw × 100vh`、边框内边距清零 → **全屏铺满，不留 letterbox**。
2. 拿到源流真实分辨率（`canvas.width/height`）后，把窗口**按该比例开满屏幕可用高度**：
   `clientW = clientH × srcW/srcH`。窗口比例 == 视频比例 → 画面完整、零黑边、不变形。
3. 贴合后 1.2s 自动存一张窗口截图（`%LOCALAPPDATA%\MoonCast\shot.png`），方便远程核对。

### 两条必须记住的细节

- **视频层要让路**：`canvas.video-layer` 设 `pointer-events:none`，否则它浮上去会把点击全吃掉，**画面点不动**。
- **触摸层要同尺寸**：`canvas.touch-layer` 给同样的 `position:fixed; 100vw×100vh` 并置于其上，点击才落到正确的坐标上。
  侧栏（工具栏抽屉）`z-index` 提到触摸层之上，抽屉展开时（`html.x-side`）触摸层让路。

## v1 / v2 的失败（教训，别走回头路）

| 版本 | 做法 | 结果 |
|---|---|---|
| v1 | 客户区直接设成画布 `rect.width × rect.height` | 忽略画布上方约 **48px 的 dialog 头部** → 底部被切掉 48px（导航栏拦腰砍断） |
| v2 | 按 `innerWidth/innerHeight` 比例自校正「画布 + 左/上偏移」 | 数学上收敛了（`48.6 + 674 = 722`），但页面会把画布在对话框里居中、再叠自己的缩放 → **画布内部仍被裁**，看着还是少一截 |

**结论：不要跟页面自己的弹窗布局较劲（头部、居中、内边距、它自己的 fit 逻辑）。
直接用 `!important` CSS 把画面拍成全屏铺满，再让窗口去适应视频比例。**

## 编译

依赖：.NET Framework 4.x 的 `csc.exe`（Win10/11 自带）+ WebView2 SDK 的三个文件。

1. 取 WebView2 SDK（任选稳定版）：

   ```bash
   curl -o wv2.nupkg https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/<ver>/microsoft.web.webview2.<ver>.nupkg
   ```

   解出并放到本目录：

   - `lib/net462/Microsoft.Web.WebView2.Core.dll`
   - `lib/net462/Microsoft.Web.WebView2.WinForms.dll`
   - `runtimes/win-x64/native/WebView2Loader.dll` ← **必须和 exe 放一起**，否则启动报「无效的窗口句柄 / 找不到 WebView2Loader」

2. 编译：

   ```powershell
   .\build.ps1
   ```

   等价于：

   ```
   csc /nologo /target:winexe /platform:x64 /optimize+ /out:MoonCast.exe ^
       /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
       /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll MoonCast.cs
   ```

## 运行与部署

- 装到 `%LOCALAPPDATA%\MoonCast\`（exe + 三个 DLL；运行数据、日志、截图也落在这里）。
- 桌面快捷方式指向 `MoonCast.exe`；图标可以复用网页端那个 ico。
- 入口地址优先级：**命令行第一个参数 > 环境变量 `MOONCAST_URL` > 源码里的默认值**：

  ```
  MoonCast.exe "https://your-host:9443/"
  ```

- 证书：用内网 IP 访问时证书域名对不上，代码里用 `ServerCertificateErrorDetected → AlwaysAllow` 放行（自建环境可接受，公网请用真证书）。

| 按键 | 作用 |
|---|---|
| `F5` | 重新加载页面 |
| `Ctrl+Shift+F` | 重新贴合窗口 |
| `Ctrl+Shift+S` | 手动存一张窗口截图 |
| `Ctrl+Shift+I` | 显示日志/截图路径 |

- 日志：`%LOCALAPPDATA%\MoonCast\log.txt`（每次贴合写一行 `fit src=... -> window=... client=...`）
- 调试端口：`--remote-debugging-port=9222`（只绑回环），可用 CDP 量尺寸 / 截图
