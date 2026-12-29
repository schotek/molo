// Writes Fixtures/encrypted.molo the way Molo on Linux does, with Node's
// crypto, which is OpenSSL as there: scrypt N=2^17 r=8 p=1, AES-256-GCM with the
// tag after the text. A second implementation, so the C# one is checked against
// something it didn't write itself. Usage: node make-backup-fixture.mjs <out>
import { scryptSync, randomBytes, createCipheriv } from 'node:crypto';
import { writeFileSync } from 'node:fs';

const password = 'Žluťoučký kůň'.normalize('NFC');
const inner = {
  format: 'molo-export', version: 1,
  hosts: [
    { id: 'web-1', label: 'Web', address: 'web.example.com', port: 2222, username: 'deploy', identity: 'shared', ai: true, folder: 'Prod' },
    { id: 'db-1', label: 'Database', address: '10.0.0.5', port: 22, username: 'root', identity: 'shared', ai: false, folder: 'Prod' },
    { id: 'pi', label: '', address: 'pi.local', port: 22, username: 'pi', identity: '', ai: false, folder: '' },
  ],
  tunnels: [
    { id: 'pg', label: 'Postgres', host: 'db-1', remote: false, bindAddress: '127.0.0.1', bindPort: 15432, targetAddress: 'localhost', targetPort: 5432, unverified: false, browser: false },
  ],
  passwords: { shared: 'heslo s mezerou a ěščř' },
  knownHosts: 'web.example.com ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIHJ+Yi5iDbTH/P98yb6lYZPzXZ/x6rV2db/xShAhM5yg\n',
};
const salt = randomBytes(16), nonce = randomBytes(12);
const key = scryptSync(Buffer.from(password, 'utf8'), salt, 32, { N: 1 << 17, r: 8, p: 1, maxmem: 256 * 1024 * 1024 });
const cipher = createCipheriv('aes-256-gcm', key, nonce);
const data = Buffer.concat([cipher.update(JSON.stringify(inner), 'utf8'), cipher.final(), cipher.getAuthTag()]);
const outer = { data: data.toString('base64'), encryption: 'scrypt+aes-256-gcm', format: 'molo-export', nonce: nonce.toString('base64'), salt: salt.toString('base64'), version: 1 };
writeFileSync(process.argv[2], JSON.stringify(outer, null, 4) + '\n');
