package app.spotcheck.protocol

import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class FullBodyVisibleTests {

    private fun frameSeeing(vararg joints: Int, flags: Int = PoseFrameFlags.TARGET_LOCKED): PoseFrame = PoseFrame(
        cameraSlot = 0u,
        frameSeq = 1u,
        tsDeltaMs = 0,
        flags = flags,
        targetScore = 0.9f,
        aspectRatio = 0.75f,
        imageLandmarks = Array(PoseFrame.LANDMARK_COUNT) { i ->
            ImageLandmark(0.5f, 0.5f, if (i in joints) 0.9f else 0.1f)
        },
    )

    @Test
    fun `head and shoulders alone are not a full body`() {
        assertFalse(frameSeeing(0, 11, 12).isFullBodyVisible)
    }

    @Test
    fun `clipped ankles are not a full body`() {
        assertFalse(frameSeeing(0, 11, 12, 23, 24, 25, 26).isFullBodyVisible)
    }

    @Test
    fun `a side view counts when the near side is visible from shoulder to ankle`() {
        assertTrue(frameSeeing(11, 23, 25, 27).isFullBodyVisible)
        assertTrue(frameSeeing(12, 24, 26, 28).isFullBodyVisible)
    }

    @Test
    fun `joints split across both sides do not count`() {
        assertFalse(frameSeeing(11, 23, 26, 28).isFullBodyVisible)
    }

    @Test
    fun `an unlocked frame never counts`() {
        assertFalse(frameSeeing(11, 23, 25, 27, flags = PoseFrameFlags.NONE).isFullBodyVisible)
    }
}
