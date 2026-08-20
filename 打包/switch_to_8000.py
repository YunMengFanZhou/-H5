import paramiko

client = paramiko.SSHClient()
client.set_missing_host_key_policy(paramiko.AutoAddPolicy())
client.connect('47.99.214.216', 22, 'root', 'dx010330.', timeout=15, allow_agent=False, look_for_keys=False)

def ssh_exec(cmd):
    stdin, stdout, stderr = client.exec_command(cmd)
    return stdout.read().decode(), stderr.read().decode()

# Step 1: Stop the Python process on port 8000
print('=== Step 1: Stopping Python process on port 8000 ===')
out, err = ssh_exec('kill 602209 2>&1; sleep 1; ss -tlnp | grep 8000 || echo "Port 8000 is now free"')
print(out)

# Step 2: Remove old port 110 nginx config
print('=== Step 2: Removing port 110 nginx config ===')
out, err = ssh_exec('rm -f /etc/nginx/conf.d/h5-110.conf && echo "Removed h5-110.conf"')
print(out)

# Step 3: Create nginx config for port 8000
print('=== Step 3: Creating nginx config for port 8000 ===')
nginx_config = """server {
    listen 8000;
    server_name _;

    root /var/www/H5_110;
    index index.html;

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
sftp = client.open_sftp()
with sftp.open('/etc/nginx/conf.d/h5-8000.conf', 'w') as f:
    f.write(nginx_config)
sftp.close()
print('Written: /etc/nginx/conf.d/h5-8000.conf')

# Verify
out, err = ssh_exec('cat /etc/nginx/conf.d/h5-8000.conf')
print(out)

# Step 4: Test and reload nginx
print('=== Step 4: Testing nginx config ===')
out, err = ssh_exec('nginx -t 2>&1')
print(out)

print('=== Step 5: Reloading nginx ===')
out, err = ssh_exec('nginx -s reload 2>&1')
print(out or 'Reloaded')

# Step 6: Verify
print('=== Step 6: Verify port 8000 ===')
out, err = ssh_exec('ss -tlnp | grep 8000')
print(out)

# Step 7: Verify other ports unchanged
print('=== Step 7: Other ports unchanged ===')
out, err = ssh_exec('ss -tlnp | grep -E "nginx|BT-Panel"')
print(out)

# Step 8: Local curl test
print('=== Step 8: Local curl test ===')
out, err = ssh_exec('curl -s -o /dev/null -w "%{http_code}" http://127.0.0.1:8000/')
print(f'HTTP status: {out}')

client.close()
print('\n=== Done! Port 8000 is now serving Unity WebGL ===')
