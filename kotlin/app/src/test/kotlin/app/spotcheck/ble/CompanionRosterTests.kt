package app.spotcheck.ble

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CompanionRosterTests {
    private val roster = CompanionRoster(giveUpAfterMs = 1_000)

    @Test
    fun `a companion that drops out gets its slot back`() {
        roster.connected("a", roster.slotFor("a"), "Pixel 5")
        roster.connected("b", roster.slotFor("b"), "Beam Pro")
        roster.lost("a", nowMs = 100)

        assertEquals(listOf("a"), roster.missing(nowMs = 200).map { it.key })
        assertEquals(1, roster.slotFor("a"))
        assertEquals("another phone must not take the missing one's slot", 3, roster.slotFor("c"))

        roster.connected("a", roster.slotFor("a"), "Pixel 5")
        assertTrue(roster.missing(nowMs = 300).isEmpty())
        assertEquals(listOf(1, 2), roster.all().map { it.cameraSlot })
    }

    @Test
    fun `only a missing companion is reconnected without the lifter asking`() {
        assertFalse("a stranger's phone", roster.shouldConnect("x", pairingNew = false))
        assertTrue(roster.shouldConnect("x", pairingNew = true))

        roster.connected("a", 1, "Pixel 5")
        assertFalse("already connected", roster.shouldConnect("a", pairingNew = true))
        roster.lost("a", nowMs = 0)
        assertTrue(roster.shouldConnect("a", pairingNew = false))
    }

    @Test
    fun `an unpaired companion stays unpaired`() {
        roster.connected("a", 1, "Pixel 5")
        roster.forget("a")
        roster.lost("a", nowMs = 0)

        assertTrue(roster.missing(nowMs = 0).isEmpty())
        assertFalse(roster.shouldConnect("a", pairingNew = false))
    }

    @Test
    fun `the search ends after a while, counted from the first drop`() {
        roster.connected("a", 1, "Pixel 5")
        roster.lost("a", nowMs = 0)
        roster.lost("a", nowMs = 900)

        assertEquals(1, roster.missing(nowMs = 999).size)
        assertTrue(roster.missing(nowMs = 1_000).isEmpty())
        assertTrue(roster.all().isEmpty())
    }
}
