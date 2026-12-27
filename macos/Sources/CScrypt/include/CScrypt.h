#include <stddef.h>
#include <stdint.h>
int molo_scrypt(const uint8_t *password, size_t length, const uint8_t salt[16], uint8_t key[32]);
