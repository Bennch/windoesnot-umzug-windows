# Chromium credential envelope v1

The optional data-only handoff contains `chromium-chrome.igcred`, `chromium-edge.igcred` and/or `chromium-brave.igcred` in the handoff root, one per browser with extracted logins. Only the current Windows user's browser data is decrypted. The user supplies a separate password, which is never written into the handoff.

Each file is exactly the bytes produced by `CredentialProtector.Protect`:

| Offset | Size | Content |
|---|---:|---|
| 0 | 8 | ASCII magic and version `IGCRD001` |
| 8 | 16 | random PBKDF2 salt |
| 24 | 12 | random AES-GCM nonce |
| 36 | variable | ciphertext |
| end − 16 | 16 | AES-GCM authentication tag |

The key is PBKDF2-HMAC-SHA256 of the UTF-8 password, 600,000 iterations, 32-byte output. Cipher is AES-256-GCM without associated data. The plaintext is UTF-8 JSON with `browser`, `logins` (objects containing `url`, `username`, `password`), and `cookies` (empty in this flow). Authenticate before consuming any plaintext. Browser-protected v20 entries are not decrypted. No plaintext credential file is produced.
