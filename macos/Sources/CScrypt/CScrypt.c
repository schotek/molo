#include "CScrypt.h"
#include <sodium.h>

int molo_scrypt(const uint8_t *password, size_t length, const uint8_t salt[16], uint8_t key[32]) {
    if (sodium_init() < 0) return -1;
    return crypto_pwhash_scryptsalsa208sha256_ll(password, length, salt, 16, 1 << 17, 8, 1, key, 32);
}
