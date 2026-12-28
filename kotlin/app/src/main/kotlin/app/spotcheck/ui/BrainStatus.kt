package app.spotcheck.ui

import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.PlainTooltip
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TooltipAnchorPosition
import androidx.compose.material3.TooltipBox
import androidx.compose.material3.TooltipDefaults
import androidx.compose.material3.rememberTooltipState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.spotcheck.net.ConnectionState
import app.spotcheck.protocol.v1.SaveStatus
import kotlinx.coroutines.launch

enum class BrainLight(val color: Color) {
    GOOD(Color(0xFF22C55E)),
    WAITING(Color(0xFFF59E0B)),
    BAD(Color(0xFFEF4444)),
}

/** What the lifter should know about the Brain right now, in words they can act on. */
data class BrainStatus(val light: BrainLight, val title: String, val detail: String)

/** [reachable] is the lobby's check, and null while it runs. During a workout only the live connection counts. */
fun brainStatusOf(connection: ConnectionState, reachable: Boolean?, inWorkout: Boolean): BrainStatus = when {
    connection == ConnectionState.CONNECTED ->
        BrainStatus(BrainLight.GOOD, "Brain connected", "Reps are counted during a set.")
    connection == ConnectionState.CONNECTING ->
        BrainStatus(BrainLight.WAITING, "Connecting to the Brain…", "Reps aren't counted until it connects.")
    connection == ConnectionState.RECONNECTING ->
        BrainStatus(BrainLight.BAD, "Brain connection lost", "Reps aren't being counted. Reconnecting by itself.")
    inWorkout ->
        BrainStatus(BrainLight.BAD, "Brain not connected", "Reps aren't being counted. End the workout and start it again.")
    reachable == true ->
        BrainStatus(BrainLight.GOOD, "Brain ready", "It connects when you start a workout.")
    reachable == false ->
        BrainStatus(BrainLight.BAD, "Can't reach Brain", "Check that it's running and that this phone is on the right network.")
    else ->
        BrainStatus(BrainLight.WAITING, "Checking Brain…", "Looking for it on the network.")
}

/** A colored dot, with an exclamation mark when something is wrong so it doesn't rely on color alone. */
@Composable
private fun BrainDot(light: BrainLight) {
    Box(
        modifier = Modifier.size(18.dp).background(light.color, CircleShape),
        contentAlignment = Alignment.Center,
    ) {
        if (light == BrainLight.BAD) {
            Text("!", color = Color.White, fontSize = 13.sp, lineHeight = 13.sp, fontWeight = FontWeight.Bold)
        }
    }
}

/** The Brain's status light. Tapping it explains the color. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BrainStatusLight(status: BrainStatus, modifier: Modifier = Modifier) {
    val scope = rememberCoroutineScope()
    val tooltip = rememberTooltipState(isPersistent = true)
    TooltipBox(
        positionProvider = TooltipDefaults.rememberTooltipPositionProvider(TooltipAnchorPosition.Below),
        tooltip = {
            PlainTooltip {
                Text("${status.title}\n${status.detail}", fontFamily = GoogleSansText, fontSize = 14.sp, lineHeight = 19.sp)
            }
        },
        state = tooltip,
        modifier = modifier,
    ) {
        Box(
            modifier = Modifier
                .size(44.dp)
                .semantics { contentDescription = status.title }
                .clickable { scope.launch { tooltip.show() } },
            contentAlignment = Alignment.Center,
        ) {
            BrainDot(status.light)
        }
    }
}

/** The menu's Brain section: status, how this phone reaches it, and anything not saved yet. */
@Composable
fun BrainStatusDetails(status: BrainStatus, baseUrl: String, saveStatus: SaveStatus?, onCheckNow: () -> Unit) {
    val palette = SpotCheckPalette.colors
    val overUsb = Uri.parse(baseUrl).host in setOf("127.0.0.1", "localhost")
    val failed = saveStatus?.failedSets ?: 0
    val pending = saveStatus?.pendingSets ?: 0
    Column(
        modifier = Modifier.padding(horizontal = 20.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            BrainDot(status.light)
            Text(status.title, color = palette.text, fontFamily = GoogleSansText, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        }
        Text(status.detail, color = palette.muted, fontFamily = GoogleSansText, fontSize = 13.sp)
        Text(
            text = if (overUsb) "$baseUrl (through the USB cable)" else baseUrl,
            color = palette.muted,
            fontFamily = GoogleSansText,
            fontSize = 12.sp,
        )
        if (failed > 0) {
            Text("${countSets(failed)} couldn't be saved.", color = palette.danger, fontFamily = GoogleSansText, fontSize = 13.sp)
        }
        if (pending > 0) {
            Text("${countSets(pending)} not saved yet.", color = palette.warn, fontFamily = GoogleSansText, fontSize = 13.sp)
        }
        if (status.light != BrainLight.GOOD) {
            TextButton(onClick = onCheckNow) {
                Text("Try now", color = palette.accent, fontFamily = GoogleSansText)
            }
        }
    }
}

internal fun countSets(count: Int): String = if (count == 1) "1 set" else "$count sets"
