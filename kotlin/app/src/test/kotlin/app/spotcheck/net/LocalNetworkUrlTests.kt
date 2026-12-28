package app.spotcheck.net

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class LocalNetworkUrlTests {
    @Test
    fun `home, tailscale and local names need the permission`() {
        for (url in listOf("192.168.1.20:5000", "http://10.0.0.4:5000", "http://172.16.0.2", "http://100.100.1.2:5000", "http://brain.local:5000", "http://brain:5000")) {
            assertTrue(url, BrainHubClient.isLocalNetworkUrl(url))
        }
    }

    @Test
    fun `the usb address and public servers do not`() {
        for (url in listOf("http://127.0.0.1:5000", "http://localhost:5000", "https://brain.example.com", "http://172.32.0.1", "http://100.128.0.1")) {
            assertFalse(url, BrainHubClient.isLocalNetworkUrl(url))
        }
    }
}
