package dev.gamesimulation.fc

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test

class CloudStorageTest {
    @Test
    fun productionUpgradeKeepsLocalSavesIsolatedByUserAndServer() {
        val production = "https://rewind.kinokoko.online"
        val previous = sha256("http://123.57.3.96:10105\nalice".toByteArray())
        assertEquals(previous, cloudStorageScope(production, "alice"))
        assertNotEquals(previous, cloudStorageScope(production, "bob"))
        assertNotEquals(previous, cloudStorageScope("https://other.example", "alice"))
    }
}
