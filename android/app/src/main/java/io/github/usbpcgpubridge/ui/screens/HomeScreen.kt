package io.github.usbpcgpubridge.ui.screens

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Computer
import androidx.compose.material.icons.filled.SportsEsports
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material.icons.filled.VideogameAsset
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.usbpcgpubridge.data.GameProfile
import io.github.usbpcgpubridge.protocol.GameEntry
import io.github.usbpcgpubridge.session.LinkStatus
import io.github.usbpcgpubridge.session.SessionPhase
import io.github.usbpcgpubridge.session.SessionUiState
import io.github.usbpcgpubridge.ui.components.SectionCard
import io.github.usbpcgpubridge.ui.components.StatusPill

/** Connect card + game library (one tap = apply profile + launch on the PC + open stream). */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun HomeScreen(
    state: SessionUiState,
    profiles: List<GameProfile>,
    pairedHost: String?,
    onConnect: () -> Unit,
    onDisconnect: () -> Unit,
    onLaunch: (GameEntry?) -> Unit,
    onEditProfile: (GameEntry) -> Unit,
    onTroubleshoot: () -> Unit,
) {
    val connected = (state.status as? LinkStatus.Phase)?.phase.let { it == SessionPhase.STREAMING || it == SessionPhase.PAUSED }
    val games = state.hostInfo?.games.orEmpty()
    val profiled = profiles.map { it.gameId }.toSet()

    LazyVerticalGrid(
        columns = GridCells.Adaptive(minSize = 160.dp),
        modifier = Modifier.fillMaxSize(),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(16.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }) {
            ConnectCard(state, pairedHost, connected, onConnect, onDisconnect, onTroubleshoot)
        }
        if (connected) {
            item(span = { GridItemSpan(maxLineSpan) }) {
                Text("Library", style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(top = 8.dp).semantics { heading() })
            }
            item {
                GameTile("PC Desktop", Icons.Filled.Computer, false, onClick = { onLaunch(null) }, onLongClick = null)
            }
            items(games, key = { it.id }) { g ->
                GameTile(
                    g.name,
                    if (g.type == "steam") Icons.Filled.SportsEsports else Icons.Filled.VideogameAsset,
                    g.id in profiled,
                    onClick = { onLaunch(g) },
                    onLongClick = { onEditProfile(g) },
                )
            }
            if (games.isEmpty()) {
                item(span = { GridItemSpan(maxLineSpan) }) {
                    Text(
                        "No launch profiles yet. Add Steam games, emulators or custom apps in the PC app's Profiles tab.",
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        }
    }
}

@Composable
private fun ConnectCard(
    state: SessionUiState, pairedHost: String?, connected: Boolean,
    onConnect: () -> Unit, onDisconnect: () -> Unit, onTroubleshoot: () -> Unit,
) {
    SectionCard {
        Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                Column(Modifier.weight(1f)) {
                    Text(state.hostInfo?.hostName ?: pairedHost ?: "Your PC", style = MaterialTheme.typography.headlineSmall, modifier = Modifier.semantics { heading() })
                    state.hostInfo?.gpu?.name.orEmpty().takeIf { it.isNotBlank() }?.let {
                        Text(it, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                    state.endpoint?.takeIf { connected }?.let {
                        Text("via $it", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
                StatusPill(state.status)
            }
            when (val s = state.status) {
                LinkStatus.Idle -> Button(onClick = onConnect, modifier = Modifier.fillMaxWidth().height(52.dp)) { Text("Connect over USB") }
                LinkStatus.Searching, is LinkStatus.Reconnecting -> Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 3.dp)
                    Text(if (s is LinkStatus.Reconnecting) "Link dropped (${s.reason}). Retrying…" else "Make sure the cable is plugged in and the PC app is running.", Modifier.weight(1f))
                    OutlinedButton(onClick = onDisconnect) { Text("Cancel") }
                }
                is LinkStatus.Failed -> Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(failureText(s), color = MaterialTheme.colorScheme.error)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Button(onClick = onConnect) { Text("Try again") }
                        FilledTonalButton(onClick = onTroubleshoot) { Text("Troubleshoot") }
                    }
                }
                is LinkStatus.Phase -> if (connected) {
                    OutlinedButton(onClick = onDisconnect) { Text("Disconnect") }
                } else {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 3.dp)
                        Text(if (s.phase == SessionPhase.PAIRING) "Enter the PIN shown on your PC" else "Setting up the stream…")
                    }
                }
            }
        }
    }
}

fun failureText(s: LinkStatus.Failed) = when (s.reason) {
    "no-host" -> "Couldn't find the PC. Check the cable, USB debugging and that the PC app is running."
    "bad-pin" -> "Wrong PIN. Try pairing again."
    "revoked", "bad-token" -> "This phone was unpaired on the PC. Pair again with a new PIN."
    "rate-limited" -> "Too many wrong PINs. Pairing is locked for 10 minutes — try again after that."
    "protocol-version" -> "The PC app and this app are different versions. Update both from GitHub Releases."
    "host-shutdown" -> "The PC app was closed."
    "busy" -> "Another device is streaming from this PC. Disconnect it first, then try again."
    else -> "Disconnected: ${s.reason}"
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun GameTile(name: String, icon: androidx.compose.ui.graphics.vector.ImageVector, hasProfile: Boolean, onClick: () -> Unit, onLongClick: (() -> Unit)?) {
    Card(
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
        modifier = Modifier
            .fillMaxWidth()
            .aspectRatio(1f)
            .combinedClickable(onClick = onClick, onLongClick = onLongClick, onClickLabel = "Play $name", onLongClickLabel = onLongClick?.let { "Edit profile" }, role = Role.Button),
    ) {
        Box(Modifier.fillMaxSize().padding(12.dp)) {
            Icon(icon, contentDescription = null, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(40.dp).align(Alignment.Center))
            Text(name, style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.align(Alignment.BottomStart))
            if (onLongClick != null) {
                IconButton(onClick = onLongClick, modifier = Modifier.align(Alignment.TopEnd)) {
                    Icon(Icons.Filled.Tune, contentDescription = "Edit $name profile", tint = if (hasProfile) MaterialTheme.colorScheme.secondary else MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }
    }
}
