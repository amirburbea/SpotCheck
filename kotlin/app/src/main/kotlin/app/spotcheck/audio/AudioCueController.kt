package app.spotcheck.audio

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioFocusRequest
import android.media.AudioManager
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import app.spotcheck.protocol.v1.AudioFocusMode
import java.util.Locale
import java.util.UUID

interface AudioCueController {
    fun speakCue(text: String, focusMode: AudioFocusMode)
    fun shutdown()
}

/**
 * Tier-1 local TTS cue player with Android Audio Focus (DUCK / PAUSE) so Spotify and
 * YouTube Music dip or pause smoothly in Bluetooth headphones and always resume cleanly.
 */
class AndroidAudioCueController(context: Context) : AudioCueController {
    private val audioManager = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
    private var activeFocusRequest: AudioFocusRequest? = null
    @Volatile private var ready = false

    private val tts: TextToSpeech = TextToSpeech(context.applicationContext) { status ->
        if (status == TextToSpeech.SUCCESS) {
            tts.language = Locale.US
            tts.setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_ASSISTANCE_NAVIGATION_GUIDANCE)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                    .build(),
            )
            ready = true
            // Pre-warm the TTS engine so the first "Go" cue has minimal cold-start latency.
            tts.playSilentUtterance(1L, TextToSpeech.QUEUE_ADD, "lead-warmup")
        }
    }.apply {
        setOnUtteranceProgressListener(object : UtteranceProgressListener() {
            override fun onStart(utteranceId: String?) = Unit
            override fun onDone(utteranceId: String?) {
                if (utteranceId?.startsWith("lead-") != true) abandonFocus()
            }
            @Deprecated("Deprecated in Java")
            override fun onError(utteranceId: String?) = abandonFocus()
            override fun onError(utteranceId: String?, errorCode: Int) = abandonFocus()
        })
    }

    override fun speakCue(text: String, focusMode: AudioFocusMode) {
        if (!ready || text.isBlank()) return
        requestFocus(focusMode)
        // Give Android's music-ducking ramp ~350 ms to fade down before the first syllable speaks.
        if (focusMode == AudioFocusMode.AUDIO_FOCUS_MODE_DUCK ||
            focusMode == AudioFocusMode.AUDIO_FOCUS_MODE_PAUSE
        ) {
            tts.playSilentUtterance(DUCK_LEAD_IN_MS, TextToSpeech.QUEUE_FLUSH, "lead-${UUID.randomUUID()}")
            tts.speak(text, TextToSpeech.QUEUE_ADD, null, UUID.randomUUID().toString())
        } else {
            tts.speak(text, TextToSpeech.QUEUE_FLUSH, null, UUID.randomUUID().toString())
        }
    }

    override fun shutdown() {
        abandonFocus()
        tts.stop()
        tts.shutdown()
    }

    private fun requestFocus(mode: AudioFocusMode) {
        val gain = when (mode) {
            AudioFocusMode.AUDIO_FOCUS_MODE_PAUSE -> AudioManager.AUDIOFOCUS_GAIN_TRANSIENT
            AudioFocusMode.AUDIO_FOCUS_MODE_DUCK -> AudioManager.AUDIOFOCUS_GAIN_TRANSIENT_MAY_DUCK
            else -> return
        }

        val req = AudioFocusRequest.Builder(gain)
            .setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_ASSISTANCE_NAVIGATION_GUIDANCE)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                    .build(),
            )
            .build()
        activeFocusRequest = req
        audioManager.requestAudioFocus(req)
    }

    private fun abandonFocus() {
        activeFocusRequest?.let { audioManager.abandonAudioFocusRequest(it) }
        activeFocusRequest = null
    }

    companion object {
        private const val DUCK_LEAD_IN_MS = 350L
    }
}
