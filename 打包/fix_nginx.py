import paramiko

host = '47.99.214.216'
user = 'root'
pwd = 'dx010330.'

client = paramiko.SSHClient()
client.set_missing_host_key_policy(paramiko.AutoAddPolicy())
client.connect(host, 22, user, pwd, timeout=15, allow_agent=False, look_for_keys=False)

# Read current config
stdin, stdout, stderr = client.exec_command('cat /etc/nginx/conf.d/webgl-9000.conf')
current = stdout.read().decode()
print('=== Current config ===')
print(current)

# Replace br with gzip
new_config = current.replace('Content-Encoding br', 'Content-Encoding gzip')
print('=== New config ===')
print(new_config)

# Write new config using a temp file approach
# First write to a temp file
sftp = client.open_sftp()
with sftp.open('/etc/nginx/conf.d/webgl-9000.conf', 'w') as f:
    f.write(new_config)
sftp.close()

# Verify
stdin, stdout, stderr = client.exec_command('cat /etc/nginx/conf.d/webgl-9000.conf')
print('=== Verified config ===')
print(stdout.read().decode())

# Test and reload
stdin, stdout, stderr = client.exec_command('nginx -t 2>&1')
print('=== Nginx test ===')
out = stdout.read().decode()
err = stderr.read().decode()
print(out, err)

stdin, stdout, stderr = client.exec_command('nginx -s reload 2>&1')
print('=== Nginx reload ===')
out = stdout.read().decode()
err = stderr.read().decode()
print(out, err)

client.close()
print('Done!')
