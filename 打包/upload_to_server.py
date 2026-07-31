import paramiko
import os
import sys

HOST = '47.99.214.216'
USER = 'root'
PWD = 'dx010330.'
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
    client.connect(HOST, 22, USER, PWD, timeout=15, allow_agent=False, look_for_keys=False)
    print('Connected to server.')

    # Step 1: Ensure target directory exists
    print('\n=== Ensuring target directory exists ===')
    out, err = ssh_exec(client, 'mkdir -p /var/www/H5_100/Build')
    if err:
        print('STDERR:', err)
    print('Directory ready: /var/www/H5_100/')

    # Step 2: Check current content
    print('\n=== Current content of /var/www/H5_100/ ===')
    out, err = ssh_exec(client, 'ls -la /var/www/H5_100/')
    print(out)
    if err:
        print('STDERR:', err)

    # Step 3: Upload via SFTP
    print('\n=== Uploading files ===')
    sftp = client.open_sftp()

    # Upload index.html
    local_index = os.path.join(LOCAL_DIR, 'index.html')
    remote_index = REMOTE_ROOT + '/index.html'
    sftp.put(local_index, remote_index)
    print(f'Uploaded: index.html')

    # Upload Build directory
    local_build = os.path.join(LOCAL_DIR, 'Build')
    remote_build = REMOTE_ROOT + '/Build'
    try:
        sftp.mkdir(remote_build)
    except:
        pass  # directory might already exist

    for fname in os.listdir(local_build):
        local_path = os.path.join(local_build, fname)
        remote_path = remote_build + '/' + fname
        if os.path.isfile(local_path):
            size_mb = os.path.getsize(local_path) / (1024*1024)
            print(f'Uploading: Build/{fname} ({size_mb:.1f} MB)...')
            sftp.put(local_path, remote_path)
            print(f'  Done: Build/{fname}')

    sftp.close()
    print('\nAll files uploaded!')

    # Step 4: Verify
    print('\n=== Verifying uploaded files ===')
    out, err = ssh_exec(client, 'ls -laR /var/www/H5_100/')
    print(out)

    # Step 5: Check if port 100 is still running fine (only check, don't modify)
    print('\n=== Checking port 100 status ===')
    out, err = ssh_exec(client, 'netstat -tlnp | grep ":100 " 2>/dev/null || echo "Port 100 not found in netstat"')
    print('Port 100 status:', out)

    # Verify port 9000 is not affected
    out, err = ssh_exec(client, 'netstat -tlnp | grep 9000 2>/dev/null || echo "Port 9000 not found"')
    print('Port 9000 status:', out)

    client.close()
    print('\n=== Done! ===')

if __name__ == '__main__':
    main()
