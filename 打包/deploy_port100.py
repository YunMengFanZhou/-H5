import paramiko
import os
import sys

HOST = '47.99.214.216'
USER = 'root'
PWD = 'dx010330.'
SSH_PORT = 22
REMOTE_ROOT = '/var/www/H5_100'
LOCAL_DIR = r'E:\Git\仿数控编程交互H5\仿数控编程交互H5\打包'

def ssh_exec(client, cmd):
    stdin, stdout, stderr = client.exec_command(cmd)
    out = stdout.read().decode()
    err = stderr.read().decode()
    return out, err

def main():
    client = paramiko.SSHClient()
    client.set_missing_host_key_policy(paramiko.AutoAddPolicy())

    print('=== Connecting to server ===')
    client.connect(HOST, SSH_PORT, USER, PWD, timeout=15, allow_agent=False, look_for_keys=False)
    print('Connected to server.\n')

    # ============================================================
    # Step 1: Clear ALL existing content in /var/www/H5_100/
    # ============================================================
    print('=== Step 1: Clearing old content from /var/www/H5_100/ ===')
    out, err = ssh_exec(client, 'ls -la /var/www/H5_100/ 2>/dev/null')
    if out:
        print('Current content:')
        print(out)
    else:
        print('Directory is empty or does not exist.')

    # Remove everything inside /var/www/H5_100/ (safe: only this directory)
    out, err = ssh_exec(client, 'rm -rf /var/www/H5_100/* /var/www/H5_100/.*  2>/dev/null; echo "Cleared"')
    print('Old content cleared:', 'Cleared' in out)

    # Ensure directory exists
    out, err = ssh_exec(client, 'mkdir -p /var/www/H5_100/Build')
    print('Directory ensured: /var/www/H5_100/Build\n')

    # ============================================================
    # Step 2: Upload files via SFTP
    # ============================================================
    print('=== Step 2: Uploading files ===')
    sftp = client.open_sftp()

    # Upload index.html
    local_index = os.path.join(LOCAL_DIR, 'index.html')
    remote_index = REMOTE_ROOT + '/index.html'
    sftp.put(local_index, remote_index)
    print(f'Uploaded: index.html')

    # Upload Build directory (each file individually)
    local_build = os.path.join(LOCAL_DIR, 'Build')
    for fname in os.listdir(local_build):
        local_path = os.path.join(local_build, fname)
        remote_path = REMOTE_ROOT + '/Build/' + fname
        if os.path.isfile(local_path):
            size_mb = os.path.getsize(local_path) / (1024*1024)
            print(f'Uploading: Build/{fname} ({size_mb:.1f} MB)...')
            sftp.put(local_path, remote_path)
            print(f'  Done: Build/{fname}')

    sftp.close()
    print('All files uploaded!\n')

    # ============================================================
    # Step 3: Verify uploaded files
    # ============================================================
    print('=== Step 3: Verifying uploaded files ===')
    out, err = ssh_exec(client, 'ls -laR /var/www/H5_100/')
    print(out)

    # ============================================================
    # Step 4: Check nginx config for port 100
    # ============================================================
    print('=== Step 4: Checking nginx config for port 100 ===')
    out, err = ssh_exec(client, 'ls /etc/nginx/conf.d/')
    print('Nginx conf.d contents:')
    print(out)

    # Check if port 100 config exists
    out, err = ssh_exec(client, 'grep -r "listen 100" /etc/nginx/conf.d/ 2>/dev/null || echo "No port 100 config found!"')
    print('Port 100 nginx config:', out)

    # Check port 100 status
    out, err = ssh_exec(client, 'ss -tlnp | grep ":100 " 2>/dev/null || echo "Port 100 not listening"')
    print('Port 100 listening status:', out)

    # ============================================================
    # Step 5: Ensure nginx is serving port 100 correctly
    # ============================================================
    # If no port 100 config exists, we might need to check the default or create one
    # Look for existing H5-related configs
    print('=== Step 5: Checking for H5-related nginx configs ===')
    out, err = ssh_exec(client, 'ls /etc/nginx/conf.d/ | grep -i h5')
    print('H5 configs:', out if out else 'None found')

    # Also check the main nginx.conf
    out, err = ssh_exec(client, 'grep -r "listen" /etc/nginx/conf.d/*.conf 2>/dev/null')
    print('All listen directives:')
    print(out)

    # ============================================================
    # Step 6: Verify other ports are not affected
    # ============================================================
    print('=== Step 6: Verifying other ports are unaffected ===')
    out, err = ssh_exec(client, 'ss -tlnp | grep nginx')
    print('All nginx listening ports:')
    print(out)

    # Test with curl on localhost
    print('=== Step 7: Local curl test on port 100 ===')
    out, err = ssh_exec(client, 'curl -s -o /dev/null -w "HTTP_Status: %{http_code}, Size: %{size_download} bytes" http://127.0.0.1:100/ 2>&1')
    print('Curl test:', out)

    client.close()
    print('\n=== Deployment to Port 100 Complete! ===')

if __name__ == '__main__':
    main()
