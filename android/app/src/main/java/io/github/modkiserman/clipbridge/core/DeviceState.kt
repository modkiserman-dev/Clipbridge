package io.github.modkiserman.clipbridge.core

import org.json.JSONObject
import java.security.KeyPair

/** Where [DeviceState] keeps its (already serialized) data. Android encrypts it with a Keystore key. */
interface SecureStore {
    fun load(): String?
    fun save(value: String)
}

class MemoryStore : SecureStore {
    var value: String? = null
    override fun load() = value
    override fun save(value: String) { this.value = value }
}

/** This device's identity, its group secret and the known members. */
class DeviceState(private val store: SecureStore, private val defaultName: String) {
    private val lock = Any()
    private val listeners = mutableListOf<() -> Unit>()
    val deviceId: String
    val key: KeyPair
    private var name: String?
    private var group: Group
    private var members: Map<String, Member>
    private var cursor: String?
    /** Access token for the relay server, kept encrypted with the rest of this state. */
    private var token: String?

    init {
        val saved = store.load()?.let { JSONObject(it) }
        if (saved != null) {
            deviceId = saved.getString("deviceId")
            key = Crypto.loadKey(Crypto.fromB64(saved.getString("key")), Crypto.fromB64(saved.getString("pub")))
            name = saved.optString("name").takeIf { it.isNotEmpty() }
            group = Group.fromJson(saved.getJSONObject("group"))
            cursor = saved.optString("cursor").takeIf { it.isNotEmpty() }
            token = saved.optString("token").takeIf { it.isNotEmpty() }
            val m = saved.optJSONObject("members") ?: JSONObject()
            members = m.keys().asSequence().associateWith { id ->
                val o = m.getJSONObject(id)
                Member(o.getString("name"), o.optString("platform"), o.optString("pub").takeIf { it.isNotEmpty() }, o.optLong("lastSeen"), o.optBoolean("away"))
            }
        } else {
            deviceId = Crypto.b64(Crypto.random(16))
            key = Crypto.newKey()
            name = null
            group = Group.create()
            members = emptyMap()
            cursor = null
            token = null
            save()
        }
    }

    private fun save() {
        val m = JSONObject()
        members.forEach { (id, v) -> m.put(id, JSONObject().put("name", v.name).put("platform", v.platform).put("pub", v.pub ?: "").put("lastSeen", v.lastSeen).put("away", v.away)) }
        store.save(
            JSONObject()
                .put("version", 1).put("deviceId", deviceId).put("name", name ?: "")
                .put("key", Crypto.b64(key.private.encoded)).put("pub", Crypto.b64(key.public.encoded))
                .put("group", group.toJson()).put("members", m).put("cursor", cursor ?: "").put("token", token ?: "")
                .toString()
        )
    }

    fun addListener(listener: () -> Unit) = synchronized(lock) { listeners.add(listener) }
    fun removeListener(listener: () -> Unit) = synchronized(lock) { listeners.remove(listener) }

    private fun update(notify: Boolean = true, change: () -> Unit) {
        val copy = synchronized(lock) { change(); save(); listeners.toList() }
        if (notify) copy.forEach { it() }
    }

    val publicKey: String get() = Crypto.b64(key.public.encoded)
    val displayName: String get() = synchronized(lock) { name ?: defaultName }
    val currentGroup: Group get() = synchronized(lock) { group }
    val currentCursor: String? get() = synchronized(lock) { cursor }
    val currentToken: String? get() = synchronized(lock) { token }
    fun setToken(value: String?) = update { token = value?.trim()?.takeIf { it.isNotEmpty() } }

    /** Other devices, most recently active first. */
    val memberList: List<Pair<String, Member>>
        get() = synchronized(lock) { members.filterKeys { it != deviceId }.toList().sortedByDescending { it.second.lastSeen } }

    fun setName(value: String) = update { name = Crypto.cleanName(value, defaultName) }
    fun setCursor(value: String?) = update(notify = false) { cursor = value }

    fun setGroup(value: Group, keepMembers: Boolean) = update {
        value.validate()
        group = value
        cursor = null
        if (!keepMembers) members = emptyMap()
    }

    /** Records a message from a device, sent at [at] (its own clock, capped at now). */
    fun seeMember(id: String, memberName: String, platform: String?, pub: String?, at: Long) {
        if (id == deviceId) return
        val t = minOf(at, Crypto.now())
        update {
            val old = members[id]
            val newer = old == null || t > old.lastSeen
            members = members + (id to Member(Crypto.cleanName(memberName, "기기"), platform ?: old?.platform ?: "", pub ?: old?.pub,
                if (newer) t else old!!.lastSeen, if (newer) false else old!!.away))
        }
    }

    /** Marks a device as closed, so it shows as offline at once. */
    fun markAway(id: String, at: Long) {
        val t = minOf(at, Crypto.now())
        update {
            val old = members[id]
            if (old != null && t >= old.lastSeen) members = members + (id to old.copy(away = true, lastSeen = t))
        }
    }

    /** Marks the devices that sent nothing since [since] as offline. */
    fun markSilentAway(since: Long) = update {
        members = members.mapValues { (id, v) -> if (id != deviceId && !v.away && v.lastSeen < since) v.copy(away = true) else v }
    }

    fun removeMember(id: String) = update { members = members - id }
}
