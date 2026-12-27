package app.spotcheck.display

import android.app.Activity
import androidx.core.content.ContextCompat
import androidx.window.area.WindowAreaCapability
import androidx.window.area.WindowAreaController
import androidx.window.area.WindowAreaInfo
import androidx.window.area.WindowAreaSession
import androidx.window.area.WindowAreaSessionCallback
import androidx.window.core.ExperimentalWindowApi
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch

/**
 * Wraps Jetpack WindowManager Rear Display Mode so Pixel 10 Pro Fold can display the
 * wireframe on its outer OLED cover screen while facing the superior rear 1x camera.
 * Gracefully reports unavailable on standard slab phones.
 */
@OptIn(ExperimentalWindowApi::class)
class RearDisplayController(
    private val activity: Activity,
    scope: CoroutineScope,
) {
    private val controller = WindowAreaController.getOrCreate()
    private val _isAvailable = MutableStateFlow(false)
    val isAvailable: StateFlow<Boolean> = _isAvailable

    private val _isActive = MutableStateFlow(false)
    val isActive: StateFlow<Boolean> = _isActive

    private var rearAreaInfo: WindowAreaInfo? = null
    private var activeSession: WindowAreaSession? = null

    init {
        scope.launch {
            controller.windowAreaInfos.collect { infos ->
                val rear = infos.firstOrNull { it.type == WindowAreaInfo.Type.TYPE_REAR_FACING }
                rearAreaInfo = rear
                val cap = rear?.getCapability(WindowAreaCapability.Operation.OPERATION_TRANSFER_ACTIVITY_TO_AREA)
                _isAvailable.value = cap?.status == WindowAreaCapability.Status.WINDOW_AREA_STATUS_AVAILABLE
            }
        }
    }

    fun toggleRearDisplay() {
        if (_isActive.value) {
            activeSession?.close()
            activeSession = null
            _isActive.value = false
            return
        }

        val info = rearAreaInfo ?: return
        controller.transferActivityToWindowArea(
            token = info.token,
            activity = activity,
            executor = ContextCompat.getMainExecutor(activity),
            windowAreaSessionCallback = object : WindowAreaSessionCallback {
                override fun onSessionStarted(session: WindowAreaSession) {
                    activeSession = session
                    _isActive.value = true
                }

                override fun onSessionEnded(t: Throwable?) {
                    activeSession = null
                    _isActive.value = false
                }
            },
        )
    }
}
