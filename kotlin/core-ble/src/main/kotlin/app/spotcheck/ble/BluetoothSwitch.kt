package app.spotcheck.ble

import android.bluetooth.BluetoothAdapter
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter

/** Reports when the user (or airplane mode) turns Bluetooth on or off. Calls back on the main thread. */
internal class BluetoothSwitch(
    private val context: Context,
    private val onChange: (isOn: Boolean) -> Unit,
) {
    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            when (intent.getIntExtra(BluetoothAdapter.EXTRA_STATE, BluetoothAdapter.ERROR)) {
                BluetoothAdapter.STATE_ON -> onChange(true)
                BluetoothAdapter.STATE_TURNING_OFF, BluetoothAdapter.STATE_OFF -> onChange(false)
            }
        }
    }

    init {
        // Bluetooth broadcasts come from another app, so this must be exported. Only the system can send them.
        context.registerReceiver(
            receiver,
            IntentFilter(BluetoothAdapter.ACTION_STATE_CHANGED),
            Context.RECEIVER_EXPORTED,
        )
    }

    fun close() {
        runCatching { context.unregisterReceiver(receiver) }
    }
}
