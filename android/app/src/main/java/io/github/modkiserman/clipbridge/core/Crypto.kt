package io.github.modkiserman.clipbridge.core

import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.PublicKey
import java.security.SecureRandom
import java.security.spec.ECGenParameterSpec
import java.security.spec.PKCS8EncodedKeySpec
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec

/** Cryptographic building blocks shared with the Windows app. See docs/PROTOCOL.md. */
object Crypto {
    private val random = SecureRandom()
    private val salt = "ClipBridge/v1".toByteArray()
    private val p256Prefix = "3059301306072A8648CE3D020106082A8648CE3D03010703420004".chunked(2).map { it.toInt(16).toByte() }.toByteArray()

    fun b64(bytes: ByteArray): String = Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
    fun fromB64(text: String): ByteArray {
        require(text.all { it.isLetterOrDigit() && it.code < 128 || it == '-' || it == '_' }) { "base64url 형식 오류" }
        return Base64.getUrlDecoder().decode(text)
    }
    fun random(n: Int) = ByteArray(n).also { random.nextBytes(it) }
    fun sha(data: ByteArray): String = b64(MessageDigest.getInstance("SHA-256").digest(data))
    fun now() = System.currentTimeMillis()

    private fun hmac(key: ByteArray, data: ByteArray): ByteArray =
        Mac.getInstance("HmacSHA256").run { init(SecretKeySpec(key, "HmacSHA256")); doFinal(data) }

    /** HKDF-SHA256 with the fixed protocol salt and 32-byte output. */
    fun hkdf(ikm: ByteArray, info: String): ByteArray {
        val prk = hmac(salt, ikm)
        return hmac(prk, info.toByteArray() + byteArrayOf(1))
    }

    fun seal(key: ByteArray, plain: ByteArray, aad: String): ByteArray {
        val nonce = random(12)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
        cipher.updateAAD(aad.toByteArray())
        return byteArrayOf(1) + nonce + cipher.doFinal(plain)
    }

    fun open(key: ByteArray, packet: ByteArray, aad: String): ByteArray {
        require(packet.size >= 29 && packet[0] == 1.toByte()) { "암호화 형식 오류" }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, packet, 1, 12))
        cipher.updateAAD(aad.toByteArray())
        return cipher.doFinal(packet, 13, packet.size - 13)
    }

    fun pbkdf2(password: String, saltText: String, iterations: Int, bytes: Int): ByteArray {
        val spec = PBEKeySpec(password.toCharArray(), saltText.toByteArray(), iterations, bytes * 8)
        return SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(spec).encoded
    }

    fun newKey(): KeyPair = KeyPairGenerator.getInstance("EC").run { initialize(ECGenParameterSpec("secp256r1")); generateKeyPair() }
    fun publicText(key: KeyPair): String = b64(key.public.encoded)

    fun parsePublic(text: String): PublicKey {
        val spki = fromB64(text)
        require(spki.size == 91 && spki.copyOfRange(0, p256Prefix.size).contentEquals(p256Prefix)) { "P-256 공개키 형식 오류" }
        return KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(spki))
    }

    fun loadKey(privatePkcs8: ByteArray, publicSpki: ByteArray): KeyPair {
        val f = KeyFactory.getInstance("EC")
        return KeyPair(f.generatePublic(X509EncodedKeySpec(publicSpki)), f.generatePrivate(PKCS8EncodedKeySpec(privatePkcs8)))
    }

    /** Raw ECDH shared secret (the x coordinate), same as .NET DeriveRawSecretAgreement. */
    fun agree(mine: PrivateKey, peer: String): ByteArray =
        KeyAgreement.getInstance("ECDH").run { init(mine); doPhase(parsePublic(peer), true); generateSecret() }

    fun cleanName(name: String?, fallback: String): String {
        val b = StringBuilder()
        for (c in (name ?: "").trim()) if (!c.isISOControl() && b.length < 40) b.append(c)
        return if (b.isEmpty()) fallback else b.toString()
    }
}
