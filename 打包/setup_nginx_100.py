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

NGINX_CONFIG = """server {
    listen 100;
    server_name _;

    root /var/www/H5_100;
    index index.html;

    # Unity Gzip pre-compressed files: Content-Encoding + correct MIME
    location ~ \\.data\\.unityweb$ {
        add_header Content-Encoding gzip;
        default_type application/octet-stream;
        add_header Cache-Control "no-cache";
    }
    location ~ \\.wasm\\.unityweb$ {
        add_header Content-Encoding gzip;
        default_type application/wasm;
        add_header Cache-Control "no-cache";
    }
    location ~ \\.framework\\.js\\.unityweb$ {
        add_header Content-Encoding gzip;
        default_type application/javascript;
        add_header Cache-Control "no-cache";
    }

    location / {
        try_files $uri $uri/ =404;
    }
}
"""

print("=== Creating /etc/nginx/conf.d/h5-100.conf ===")
sftp = client.open_sftp()
with sftp.open('/etc/nginx/conf.d/h5-100.conf', 'w') as f:
    f.write(NGINX_CONFIG)
sftp.close()

# Verify the config was written
print("=== Written config ===")
out, err = ssh_exec('cat /etc/nginx/conf.d/h5-100.conf')
print(out)

# Test nginx config
print("=== Testing nginx config ===")
out, err = ssh_exec('nginx -t 2>&1')
print(out)
if err:
    print('STDERR:', err)

# Reload nginx
print("=== Reloading nginx ===")
out, err = ssh_exec('nginx -s reload 2>&1')
print(out)
if err:
    print('STDERR:', err)

# Verify port 100 is now listening
print("=== Port 100 status ===")
out, err = ssh_exec('netstat -tlnp | grep ":100 "')
print(out)
if not out.strip():
    print("Checking ss instead...")
    out, err = ssh_exec('ss -tlnp | grep ":100 "')
    print(out)

# Verify existing ports are still running
print("=== Port 9000 status (should NOT be affected) ===")
out, err = ssh_exec('netstat -tlnp | grep ":9000 "')
print(out)

print("=== Port 90 status (should NOT be affected) ===")
out, err = ssh_exec('netstat -tlnp | grep ":90 "')
print(out)

client.close()
print("=== Done! ===")
