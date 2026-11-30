#!/usr/bin/env bash
# 容器入口：准备证书与令牌 → 起 ws-scrcpy(127.0.0.1) + HTTPS 门(:9443) → 看住两个进程。
# 所有可变状态都在 /data（卷），删容器不丢令牌、证书和已配对的手机。
set -euo pipefail

DATA="${DATA_ROOT:-/data}"
WS_DIR="${WS_DIR:-/opt/ws}"
WS_PORT="${WS_PORT:-8000}"
GATE_PORT="${GATE_PORT:-9443}"
CERT_DAYS="${CERT_DAYS:-397}"
EXTRA_SAN="${EXTRA_SAN:-}"

log() { printf '%s %s\n' "$(date '+%F %T')" "$*"; }
die() { printf 'x %s\n' "$*" >&2; exit 1; }

mkdir -p "$DATA/certs" "$DATA/logs"
# adb 的 HOME 必须可写：每次调用 adb（连 --version 都算）都会去 mkdir $HOME/.android，
# 建不了就 core dump，表现是「设备列表永远是空的」。放在卷上，adbkey 才能跨容器存活。
export HOME="$DATA/home"
mkdir -p "$HOME"

# ── 令牌：第一次启动生成，之后一直用这个 ──
if [ ! -s "$DATA/.env" ]; then
    tok=$(head -c 24 /dev/urandom | base64 | tr -d '/+=' | head -c 24)
    ( umask 077; printf 'GATE_TOKEN=%s\n' "$tok" > "$DATA/.env" )
    log "已生成访问令牌，写在 $DATA/.env"
fi
set -a; . "$DATA/.env"; set +a
[ -n "${GATE_TOKEN:-}" ] || die "$DATA/.env 里没有 GATE_TOKEN"

# ── ws-scrcpy 配置：webPort 走 env，firstRunComplete 关掉首启向导 ──
cat > "$DATA/config.json" <<EOF
{
  "installMode": null,
  "webPort": $WS_PORT,
  "firstRunComplete": true
}
EOF

# 本机所有对外的 IPv4：跳过 docker 网桥/veth（那些只对容器内部有意义）。
# Tailscale 的 100.64/10 与局域网地址都保留 —— 全部塞进证书 SAN，
# 从哪条路打开都是绿锁（踩过：只用 ip route get 会拿到 Tailscale 地址，
# 局域网 IP 不在 SAN 里，iPhone 直接报证书错误）。
all_ips() {
    if command -v ip >/dev/null 2>&1; then
        ip -4 -o addr show scope global 2>/dev/null \
          | awk '{printf "%s %s\n", $2, $4}' \
          | awk '$1 !~ /^(docker|br-|veth|virbr|cni|flannel|podman)/ {sub(/\/.*/, "", $2); print $2}' \
          | awk '!seen[$0]++'
    fi
}

lan_ip() {
    local ip=""
    for ip in $(all_ips); do
        case "$ip" in
            192.168.*|10.*|172.1[6-9].*|172.2[0-9].*|172.3[01].*)
                printf '%s' "$ip"; return 0 ;;
        esac
    done
    ip=$(all_ips | head -1)
    if [ -z "$ip" ]; then
        ip=$(ip route get 1.1.1.1 2>/dev/null | awk '{for(i=1;i<=NF;i++) if($i=="src"){print $(i+1); exit}}')
    fi
    printf '%s' "${ip:-127.0.0.1}"
}

# 证书三种情况重签：没有 / 快过期 / 本机 IP 变了（SAN 里没这个 IP，iPhone 直接报错）
cert_stale() {
    local san="$1" cert="$DATA/certs/cert.pem"
    [ -f "$cert" ] || return 0
    openssl x509 -checkend 604800 -noout -in "$cert" >/dev/null 2>&1 || return 0
    [ "$(cat "$DATA/certs/.san_ip" 2>/dev/null)" = "$san" ] || return 0
    return 1
}

# 证书 SAN 覆盖本机全部对外 IP（局域网 + Tailscale + EXTRA_SAN 里的域名）。
# iOS 13+ 还要 extendedKeyUsage=serverAuth、有效期 ≤825 天，否则勾了信任照样报错。
gen_cert() {
    local ip; ip=$(lan_ip)
    local san="DNS:localhost,IP:127.0.0.1,IP:$ip" one
    for one in $(all_ips); do
        case "$san" in
            *"IP:$one"*) ;;
            *) san="$san,IP:$one" ;;
        esac
    done
    if [ -n "$EXTRA_SAN" ]; then
        for one in ${EXTRA_SAN//,/ }; do
            case "$one" in
                [0-9]*) san="$san,IP:$one" ;;
                *)      san="$san,DNS:$one" ;;
            esac
        done
    fi
    if cert_stale "$san"; then
        log "生成自签证书（SAN: $san，$CERT_DAYS 天）"
        openssl req -x509 -newkey rsa:2048 -nodes -days "$CERT_DAYS" \
            -keyout "$DATA/certs/key.pem" -out "$DATA/certs/cert.pem" \
            -subj "/CN=android-mirror" \
            -addext "subjectAltName=$san" \
            -addext "extendedKeyUsage=serverAuth" \
            -addext "keyUsage=digitalSignature,keyEncipherment" >/dev/null 2>&1 \
            || die "openssl 生成证书失败（需要 openssl >= 1.1.1）"
        chmod 600 "$DATA/certs/key.pem"
        printf '%s' "$san" > "$DATA/certs/.san_ip"
    fi
    printf '%s' "$ip"
}

WS_PID=""; GATE_PID=""
start_ws() {
    ( cd "$WS_DIR/dist" && exec node --require /opt/companion/loopback.js index.js ) \
        >> "$DATA/logs/ws.log" 2>&1 &
    WS_PID=$!
    log "ws-scrcpy 启动 pid=$WS_PID（只绑 127.0.0.1:$WS_PORT）"
}

start_gate() {
    # 令牌走环境变量，不上命令行——ps 能看见参数
    node /opt/companion/gate.js \
        --port "$GATE_PORT" --target "127.0.0.1:$WS_PORT" \
        --cert "$DATA/certs/cert.pem" --key "$DATA/certs/key.pem" \
        >> "$DATA/logs/gate.log" 2>&1 &
    GATE_PID=$!
    log "HTTPS 门启动 pid=$GATE_PID（0.0.0.0:$GATE_PORT）"
}

shutdown() {
    log "收到停止信号，关进程"
    [ -n "$GATE_PID" ] && kill "$GATE_PID" 2>/dev/null || true
    [ -n "$WS_PID" ] && kill "$WS_PID" 2>/dev/null || true
    exit 0
}
trap shutdown TERM INT

IP=$(gen_cert)
start_ws
sleep 2
start_gate
sleep 2

cat <<EOF

────────────────────────────────────────────
 手机 / iPad 打开： https://$IP:$GATE_PORT/
 访问令牌：        $GATE_TOKEN
 （写在 $DATA/.env，也可以从密钥文件登录页点进去复制）

 第一次用要配对你的手机（只在开头做一次）：
   1. 手机连同一个 Wi-Fi → 开发者选项 → 无线调试 → 打开
   2. 「使用配对码配对设备」→ 记下 IP:端口 和 6 位配对码
   3. docker exec -it <容器名> adb pair 手机IP:端口      （按提示输配对码）
   4. docker exec -it <容器名> adb connect 手机IP:调试端口
   5. 手机上会弹「允许 USB 调试?」→ 勾「始终允许」→ 确定
 之后手机重连、服务重启都不用再配对。
────────────────────────────────────────────

EOF

# ── 看住两个进程：谁死了都重拉，容器本身不退出 ──
while true; do
    sleep 15
    if ! kill -0 "$WS_PID" 2>/dev/null; then
        log "ws-scrcpy 退出了，重拉"
        start_ws
        sleep 2
    fi
    if ! kill -0 "$GATE_PID" 2>/dev/null; then
        log "HTTPS 门退出了，重拉"
        start_gate
    fi
done
