import paramiko

HOST = '47.99.214.216'
USER = 'root'
PWD = 'dx010330.'

client = paramiko.SSHClient()
client.set_missing_host_key_policy(paramiko.AutoAddPolicy())
client.connect(HOST, 22, USER, PWD, timeout=15, allow_agent=False, look_for_keys=False)

def ssh_exec(cmd):
    stdin, stdout, stderr = client.exec_command(cmd)
    return stdout.read().decode(), stderr.read().decode()

# 1. Test locally - curl on localhost
print("=== 1. Local curl test on port 100 ===")
out, err = ssh_exec('curl -s -o /dev/null -w "%{http_code}" http://127.0.0.1:100/ 2>&1')
print(f"HTTP status: {out}")

out, err = ssh_exec('curl -s -o /dev/null -w "Size: %{size_download}" http://127.0.0.1:100/ 2>&1')
print(f"Download size: {out}")

# 2. Check nginx error log
print("\n=== 2. Nginx error log (last 10 lines) ===")
out, err = ssh_exec('tail -10 /var/log/nginx/error.log 2>/dev/null')
print(out)

# 3. Check access log for port 100
print("=== 3. Nginx access log (last 5 lines) ===")
out, err = ssh_exec('tail -5 /var/log/nginx/access.log 2>/dev/null')
print(out)

# 4. Check firewall - firewalld
print("=== 4. Firewalld status ===")
out, err = ssh_exec('systemctl status firewalld 2>&1 | head -5')
print(out)
out, err = ssh_exec('firewall-cmd --list-all 2>&1')
print(out)

# 5. Check iptables
print("=== 5. iptables rules (filtering port 100) ===")
out, err = ssh_exec('iptables -L -n 2>&1 | head -30')
print(out)
out, err = ssh_exec('iptables -L -n | grep -i "100\|REJECT\|DROP" 2>&1')
print("Port 100 related:", out)

# 6. Check if this is Alibaba Cloud - check region/security groups
print("=== 6. Cloud platform detection ===")
out, err = ssh_exec('curl -s --connect-timeout 2 http://100.100.100.200/latest/meta-data/ 2>&1 | head -5')
print("Alibaba meta:", out or "Not Alibaba Cloud or restricted")

out, err = ssh_exec('dmidecode -s system-manufacturer 2>/dev/null || echo "N/A"')
print("System manufacturer:", out)

# 7. Check if selinux is enforcing
print("=== 7. SELinux status ===")
out, err = ssh_exec('getenforce 2>/dev/null || echo "SELinux not installed"')
print(out)

# 8. Check ss/netstat more details
print("=== 8. Listening ports detail ===")
out, err = ssh_exec('ss -tlnp 2>&1')
print(out)

client.close()
