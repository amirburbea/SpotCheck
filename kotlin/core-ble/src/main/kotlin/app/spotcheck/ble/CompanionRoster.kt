package app.spotcheck.ble

data class PairedCompanion(
    val key: String,
    val cameraSlot: Int,
    val label: String,
    /** When the link dropped, or null while connected. */
    val missingSinceMs: Long? = null,
) {
    val isConnected: Boolean get() = missingSinceMs == null
}

/**
 * Remembers which companions the lifter paired, so one that drops out gets its camera slot back when it returns.
 * One that stays away for [giveUpAfterMs] is forgotten.
 */
class CompanionRoster(private val giveUpAfterMs: Long = 15 * 60_000L) {
    private val paired = LinkedHashMap<String, PairedCompanion>()

    @Synchronized
    fun all(): List<PairedCompanion> = paired.values.sortedBy { it.cameraSlot }

    /** Whether to connect to [key]: always if it is missing, otherwise only a new one while [pairingNew]. */
    @Synchronized
    fun shouldConnect(key: String, pairingNew: Boolean): Boolean {
        val known = paired[key] ?: return pairingNew
        return !known.isConnected
    }

    /** The slot [key] had before, or the lowest one no paired companion holds. */
    @Synchronized
    fun slotFor(key: String): Int {
        paired[key]?.let { return it.cameraSlot }
        val used = paired.values.map { it.cameraSlot }.toSet()
        return (1..254).first { it !in used }
    }

    @Synchronized
    fun connected(key: String, slot: Int, label: String) {
        paired[key] = PairedCompanion(key, slot, label)
    }

    @Synchronized
    fun lost(key: String, nowMs: Long) {
        val known = paired[key] ?: return
        if (known.isConnected) paired[key] = known.copy(missingSinceMs = nowMs)
    }

    /** Companions still worth looking for. */
    @Synchronized
    fun missing(nowMs: Long): List<PairedCompanion> {
        paired.values.removeAll { c -> c.missingSinceMs?.let { nowMs - it >= giveUpAfterMs } == true }
        return paired.values.filter { !it.isConnected }
    }

    @Synchronized
    fun forget(key: String) {
        paired.remove(key)
    }

    @Synchronized
    fun clear() = paired.clear()
}
