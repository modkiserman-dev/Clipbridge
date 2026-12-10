package io.github.modkiserman.clipbridge

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import io.github.modkiserman.clipbridge.core.Crypto
import io.github.modkiserman.clipbridge.core.SecureStore
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** Keeps the device state encrypted with an AES key that never leaves Android Keystore. */
class KeystoreStore(context: Context) : SecureStore {
    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        generator.init(KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setKeySize(256).build())
        return generator.generateKey()
    }

    override fun load(): String? {
        val sealed = prefs.getString("state", null) ?: return null
        val packet = Crypto.fromB64(sealed)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, packet, 0, 12))
        return String(cipher.doFinal(packet, 12, packet.size - 12), Charsets.UTF_8)
    }

    override fun save(value: String) {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key())
        val packet = cipher.iv + cipher.doFinal(value.toByteArray())
        check(prefs.edit().putString("state", Crypto.b64(packet)).commit()) { "연결 정보를 저장하지 못했습니다." }
    }

    companion object {
        const val PREFS = "secure"
        private const val ALIAS = "clipbridge.state.v1"
    }
}
