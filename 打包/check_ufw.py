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

print("=== Adding port 100/tcp to UFW ===")
out, err = ssh_exec('ufw allow 100/tcp 2>&1')
print("add v4:", out, err)

out, err = ssh_exec('ufw allow 100/tcp comment "H5 WebGL port 100" 2>&1')
print("comment:", out, err)

# Verify
print("\n=== UFW status after adding ===")
out, err = ssh_exec('ufw status | grep "100" 2>&1')
print(out)

print("\n=== Done! Port 100 should now be accessible from external ===")

client.close()
