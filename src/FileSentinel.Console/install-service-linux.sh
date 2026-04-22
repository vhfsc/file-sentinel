#!/bin/bash
# Install File Sentinel as a systemd service on Linux
# Run this script as root or with sudo

SERVICE_NAME="file-sentinel"
INSTALL_DIR="/opt/file-sentinel"
SERVICE_USER="filesentinel"

echo "Installing $SERVICE_NAME..."

# Create service user
if ! id "$SERVICE_USER" &>/dev/null; then
    useradd -r -s /sbin/nologin "$SERVICE_USER"
fi

# Create install directory
mkdir -p "$INSTALL_DIR"
cp -r ./* "$INSTALL_DIR/"
chown -R "$SERVICE_USER:$SERVICE_USER" "$INSTALL_DIR"

# Install systemd service
cp "$INSTALL_DIR/file-sentinel.service" /etc/systemd/system/
systemctl daemon-reload
systemctl enable "$SERVICE_NAME"
systemctl start "$SERVICE_NAME"

echo ""
echo "Service installed and started."
echo "Status:  systemctl status $SERVICE_NAME"
echo "Logs:    journalctl -u $SERVICE_NAME -f"
echo "Stop:    systemctl stop $SERVICE_NAME"
echo "Remove:  systemctl disable $SERVICE_NAME && rm /etc/systemd/system/${SERVICE_NAME}.service"
