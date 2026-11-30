# syntax=docker/dockerfile:1
#
# 一条命令把「iPhone 能打开的安卓投屏网页端」装进 NAS。
#
#   docker compose -f docker/compose.yaml up -d --build
#
# 镜像里预先烘好四样东西，装的人不需要 Node、不需要 g++、不需要 git：
#   1. ws-scrcpy-web v0.5.13（bilbospocketses fork，e5eb76e）—— 本项目 web/ 的基线
#   2. web/overlay 那层体验增强（画质四档 / 抽屉工具栏 / 横屏转 90° / 切后台静音 / 截图进相册）
#   3. adb（Google platform-tools，37.x；无线调试配对要 >= 41 版协议，apt 里的 29 用不了）
#   4. scrcpy-server（取自 fork 的 assets/，与客户端严格同版本）
#
# 两个阶段：build 里装依赖 + 编译前端，runtime 只留成品 + openssl。
#
# 构建可调参数（默认值不填也能跑通）：
#   --build-arg APT_MIRROR=mirrors.aliyun.com                Debian 源
#   --build-arg NPM_REGISTRY=https://registry.npmmirror.com  npm 源
#   --build-arg PROXY=http://127.0.0.1:7890                  git clone / 下载 platform-tools 用

# 基底必须 glibc >= 2.39：上游 dist 顶部无条件 import velopack，它的原生模块
# 要求 GLIBC_2.39，bookworm(2.36) 上镜像能构建、启动立刻 exit 1。trixie=Debian13=glibc 2.41。
ARG NODE_IMAGE=node:24-trixie-slim
ARG APT_MIRROR=mirrors.aliyun.com
ARG NPM_REGISTRY=https://registry.npmmirror.com
ARG PROXY=

# ─────────────────────────────── 构建 ───────────────────────────────
FROM ${NODE_IMAGE} AS build
ARG APT_MIRROR
ARG NPM_REGISTRY
ARG PROXY
ENV DEBIAN_FRONTEND=noninteractive

RUN set -eux; \
    for f in /etc/apt/sources.list /etc/apt/sources.list.d/debian.sources; do \
      [ -f "$f" ] && sed -i "s|deb.debian.org|${APT_MIRROR}|g" "$f" || true; \
    done; \
    apt-get update; \
    apt-get -y install --no-install-recommends \
      git python3 build-essential ca-certificates curl unzip xz-utils; \
    rm -rf /var/lib/apt/lists/*

# overlay 的基线是 bilbospocketses/ws-scrcpy-web v0.5.13，不是 NetrisTV/ws-scrcpy：
# 两者源码结构不同，拉错了 apply.sh 会直接把构建搞挂。
ARG WS_REPO=https://github.com/bilbospocketses/ws-scrcpy-web.git
ARG WS_REF=e5eb76e

RUN set -eux; \
    if [ -n "$PROXY" ]; then export http_proxy="$PROXY" https_proxy="$PROXY"; fi; \
    git clone ${WS_REPO} /opt/ws; \
    cd /opt/ws; \
    git checkout ${WS_REF}; \
    rm -rf .git

COPY web/overlay /tmp/overlay
RUN bash /tmp/overlay/apply.sh /opt/ws

WORKDIR /opt/ws
# npm ci 装的是 lockfile 里的精确版本；node-pty 没有预编译包，在这里用
# build-essential 编一次，运行时就不需要编译器了（这是镜像最大的价值）。
RUN set -eux; \
    if [ -n "$PROXY" ]; then export http_proxy="$PROXY" https_proxy="$PROXY"; fi; \
    npm ci --registry="${NPM_REGISTRY}" --no-audit --no-fund; \
    npm run build; \
    node scripts/stage-seed-node-pty.mjs; \
    npm prune --omit=dev

# ── adb：platform-tools 整包塞进 <deps>/adb/，路径由 resolveAdbPath 约定 ──
ARG PLATFORM_TOOLS_URL=https://dl.google.com/android/repository/platform-tools-latest-linux.zip
# 仓库自带 dependencies/adb/（只有一个 .gitkeep），要往目录里灌而不是整目录搬，
# 否则会变成 dependencies/adb/platform-tools/adb，resolveAdbPath 找不到。
# 走代理下 dl.google.com 会偶发 TLS EOF，必须带重试，否则构建随机失败。
ARG PLATFORM_TOOLS_MIRROR=
RUN set -eux; \
    if [ -n "$PROXY" ]; then export http_proxy="$PROXY" https_proxy="$PROXY"; fi; \
    ok=0; \
    for url in ${PLATFORM_TOOLS_MIRROR:+"$PLATFORM_TOOLS_MIRROR"} "$PLATFORM_TOOLS_URL" \
               "https://dl-ssl.google.com/android/repository/platform-tools-latest-linux.zip"; do \
      for i in 1 2 3; do \
        if curl -fsSL --retry 3 --retry-delay 2 --retry-all-errors --connect-timeout 20 "$url" -o /tmp/pt.zip; then ok=1; break 2; fi; \
        echo "download retry $i: $url" >&2; sleep 2; \
      done; \
    done; \
    [ "$ok" = 1 ] || { echo "platform-tools 下载失败（代理/网络），可用 --build-arg PLATFORM_TOOLS_MIRROR=... 指定镜像" >&2; exit 1; }; \
    unzip -q /tmp/pt.zip -d /tmp; \
    mkdir -p /opt/ws/dependencies/adb; \
    cp -a /tmp/platform-tools/. /opt/ws/dependencies/adb/; \
    /opt/ws/dependencies/adb/adb version | head -2

# ── scrcpy-server：直接用 fork assets 里的那一份，版本与客户端严格一致 ──
RUN mkdir -p /opt/ws/dependencies/scrcpy-server \
 && cp /opt/ws/assets/scrcpy-server /opt/ws/dependencies/scrcpy-server/scrcpy-server \
 && cp /opt/ws/assets/scrcpy-LICENSE /opt/ws/dependencies/scrcpy-server/LICENSE 2>/dev/null || true

# ─────────────────────────────── 运行 ───────────────────────────────
FROM ${NODE_IMAGE}
ARG APT_MIRROR
ENV DEBIAN_FRONTEND=noninteractive

RUN set -eux; \
    for f in /etc/apt/sources.list /etc/apt/sources.list.d/debian.sources; do \
      [ -f "$f" ] && sed -i "s|deb.debian.org|${APT_MIRROR}|g" "$f" || true; \
    done; \
    apt-get update; \
    apt-get -y install --no-install-recommends openssl ca-certificates tini iproute2; \
    rm -rf /var/lib/apt/lists/*

COPY --from=build /opt/ws /opt/ws
COPY web/gate.js web/loopback.js /opt/companion/
COPY docker/entrypoint.sh /usr/bin/entrypoint.sh

RUN chmod +x /usr/bin/entrypoint.sh \
 && chmod +x /opt/ws/dependencies/adb/adb \
 && ln -sf /opt/ws/dependencies/adb/adb /usr/local/bin/adb \
 && mkdir -p /data

# DEPS_PATH 优先于一切：adb 和 scrcpy-server 都从镜像里读，不认宿主机 PATH。
# DATA_ROOT/HOME 指向数据卷，令牌、证书、db、日志、adbkey 都落在里面。
ENV DEPS_PATH=/opt/ws/dependencies \
    DATA_ROOT=/data \
    HOME=/data/home \
    WS_SCRCPY_DOCKER=1 \
    WS_DIR=/opt/ws \
    WS_PORT=8000 \
    GATE_PORT=9443 \
    ADB_BIN=/opt/ws/dependencies/adb/adb \
    SHOT_DIR=/sdcard/DCIM/Screenshots \
    TZ=Asia/Shanghai

VOLUME ["/data"]
# 8000 只绑回环（gate 转发过去），真正对局域网开的是 9443。
EXPOSE 8000 9443

ENTRYPOINT ["/usr/bin/tini", "--", "/usr/bin/entrypoint.sh"]
