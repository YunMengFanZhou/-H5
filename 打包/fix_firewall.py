import paramiko

client = paramiko.SSHClient()
client.set_missing_host_key_policy(paramiko.AutoAddPolicy())
client.connect('47.99.214.216', 22, 'root', 'dx010330.', timeout=15, allow_agent=False, look_for_keys=False)

def ssh_exec(cmd):
    stdin, stdout, stderr = client.exec_command(cmd)
    return stdout.read().decode(), stderr.read().decode()

# 1. Check iptables for port 110
print('=== iptables grep for 110 ===')
out, err = ssh_exec('iptables -L -n 2>&1 | grep -i 110')
print(out if out else 'NOT FOUND in iptables!')

# 2. Check IN_BT_user_port chain
print('=== IN_BT_user_port chain ===')
out, err = ssh_exec('iptables -L IN_BT_user_port -n -v 2>&1')
print(out)

# 3. Lets try the BT Panel CLI to add port
print('=== BT CLI: adding port 110 ===')
# bt 14 then option 8 is for port management. Let's try a different way.
# Check bt's command
out, err = ssh_exec('echo "8" | bt 2>&1 | head -30')
print(out[:1000])

# 4. Check if port 110 was added to iptables after ufw
print('=== Checking ufw user input chain ===')
out, err = ssh_exec('iptables -L ufw-user-input -n -v 2>&1 | grep -E "110|100|90"')
print(out)

# 5. Let's verify the overall connectivity
print('=== Final check: ss listening ===')
out, err = ssh_exec('ss -tlnp | grep -E "110|100|90"')
print(out)

client.close()
