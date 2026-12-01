package io.github.usbpcgpubridge.ui

import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationRail
import androidx.compose.material3.NavigationRailItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.windowsizeclass.WindowSizeClass
import androidx.compose.material3.windowsizeclass.WindowWidthSizeClass
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.navigation.NavGraph.Companion.findStartDestination
import androidx.navigation.NavHostController
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import io.github.usbpcgpubridge.data.Preset
import io.github.usbpcgpubridge.protocol.GameEntry
import io.github.usbpcgpubridge.session.LinkStatus
import io.github.usbpcgpubridge.session.SessionPhase
import io.github.usbpcgpubridge.ui.components.PinDialog
import io.github.usbpcgpubridge.ui.screens.HomeScreen
import io.github.usbpcgpubridge.ui.screens.OnboardingScreen
import io.github.usbpcgpubridge.ui.screens.ProfileSheet
import io.github.usbpcgpubridge.ui.screens.SettingsScreen
import io.github.usbpcgpubridge.ui.screens.StreamCallbacks
import io.github.usbpcgpubridge.ui.screens.StreamScreen
import io.github.usbpcgpubridge.ui.screens.TroubleshootScreen
import io.github.usbpcgpubridge.ui.theme.BridgeTheme

private object Routes {
    const val ONBOARDING = "onboarding"
    const val HOME = "home"
    const val STREAM = "stream"
    const val SETTINGS = "settings"
    const val TROUBLESHOOT = "troubleshoot"
}

private data class Dest(val route: String, val label: String, val icon: ImageVector)

private val topLevel = listOf(
    Dest(Routes.HOME, "Play", Icons.Filled.Home),
    Dest(Routes.TROUBLESHOOT, "Help", Icons.Filled.Build),
    Dest(Routes.SETTINGS, "Settings", Icons.Filled.Settings),
)

@Composable
fun BridgeAppUi(vm: BridgeViewModel, windowSize: WindowSizeClass) {
    val settings by vm.settings.collectAsStateWithLifecycle()
    BridgeTheme(settings.theme) {
        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
            val loaded by vm.settingsLoaded.collectAsStateWithLifecycle()
            if (loaded) AppNav(vm, windowSize)
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun AppNav(vm: BridgeViewModel, windowSize: WindowSizeClass) {
    val nav = rememberNavController()
    val state by vm.session.collectAsStateWithLifecycle()
    val settings by vm.settings.collectAsStateWithLifecycle()
    val profiles by vm.profiles.collectAsStateWithLifecycle()
    val layout by vm.layout.collectAsStateWithLifecycle()
    val activeProfile by vm.activeProfile.collectAsStateWithLifecycle()
    val expanded = windowSize.widthSizeClass != WindowWidthSizeClass.Compact
    val backStack by nav.currentBackStackEntryAsState()
    val route = backStack?.destination?.route
    var editing by remember { mutableStateOf<GameEntry?>(null) }

    // Start destination is decided once; settings load eagerly from DataStore.
    val start = remember { if (settings.onboardingDone) Routes.HOME else Routes.ONBOARDING }

    // Leave the stream screen automatically if the session ends for good.
    LaunchedEffect(state.status) {
        if (route == Routes.STREAM && (state.status is LinkStatus.Idle)) nav.popBackStack()
    }

    if (state.pinRequested) {
        PinDialog(state.hostInfo?.hostName ?: vm.pairedHost, onSubmit = vm::submitPin, onCancel = vm::cancelPairing)
    }
    editing?.let { g ->
        ProfileSheet(
            game = g, existing = profiles.firstOrNull { it.gameId == g.id }, hasGyro = vm.hasGyro,
            defaultConfig = settings.preset.config,
            onSave = { vm.saveProfile(it) }, onDelete = { vm.deleteProfile(g.id) }, onDismiss = { editing = null },
        )
    }

    val showChrome = route in topLevel.map { it.route }
    val content: @Composable (Modifier) -> Unit = { mod ->
        NavHost(nav, startDestination = start, modifier = mod) {
            composable(Routes.ONBOARDING) {
                OnboardingScreen(expanded) {
                    vm.updateSettings { it.copy(onboardingDone = true) }
                    nav.navigate(Routes.HOME) { popUpTo(Routes.ONBOARDING) { inclusive = true } }
                }
            }
            composable(Routes.HOME) {
                HomeScreen(
                    state = state, profiles = profiles, pairedHost = vm.pairedHost,
                    onConnect = vm::connect, onDisconnect = vm::disconnect,
                    onLaunch = { g -> vm.launch(g); nav.navigate(Routes.STREAM) },
                    onEditProfile = { editing = it },
                    onTroubleshoot = { nav.navigate(Routes.TROUBLESHOOT) },
                )
            }
            composable(Routes.STREAM) {
                StreamScreen(
                    state = state, settings = settings, layout = layout,
                    showController = activeProfile?.showVirtualController ?: true,
                    deadZone = activeProfile?.stickDeadZone,
                    cb = StreamCallbacks(
                        onSurface = vm::attachSurface,
                        onVisible = vm::onStreamVisible,
                        onHidden = vm::onStreamHidden,
                        onPad = vm::onVirtualPad,
                        onPassthrough = vm::onPassthrough,
                        onSettings = { t -> vm.updateSettings(t) },
                        onVolume = vm::setVolume,
                        onPreset = { p: Preset -> vm.updateSettings { it.copy(preset = p) }; vm.requestPreset(p) },
                        onMicGranted = vm::micPermissionGranted,
                        onDisconnect = { vm.disconnect(); nav.popBackStack() },
                        onExit = { nav.popBackStack() },
                    ),
                )
            }
            composable(Routes.SETTINGS) {
                SettingsScreen(
                    s = settings, pairedHost = vm.pairedHost,
                    onChange = { t -> vm.updateSettings(t) }, onVolume = vm::setVolume,
                    onUnpair = vm::unpair, onShowOnboarding = { nav.navigate(Routes.ONBOARDING) },
                )
            }
            composable(Routes.TROUBLESHOOT) {
                TroubleshootScreen(state) { vm.disconnect(); vm.connect(); nav.navigateTop(Routes.HOME) }
            }
        }
    }

    if (!showChrome) {
        content(Modifier.fillMaxSize())
        return
    }
    val connected = (state.status as? LinkStatus.Phase)?.phase == SessionPhase.STREAMING || (state.status as? LinkStatus.Phase)?.phase == SessionPhase.PAUSED
    if (expanded) {
        // Tablets, foldables (unfolded) and landscape phones: navigation rail.
        Row(Modifier.fillMaxSize()) {
            NavigationRail {
                topLevel.forEach { d ->
                    NavigationRailItem(selected = route == d.route, onClick = { nav.navigateTop(d.route) }, icon = { Icon(d.icon, null) }, label = { Text(d.label) })
                }
            }
            content(Modifier.weight(1f))
        }
    } else {
        Scaffold(
            topBar = { TopAppBar(title = { Text(if (connected) state.hostInfo?.hostName ?: "USB PC GPU Bridge" else "USB PC GPU Bridge") }) },
            bottomBar = {
                NavigationBar {
                    topLevel.forEach { d ->
                        NavigationBarItem(selected = route == d.route, onClick = { nav.navigateTop(d.route) }, icon = { Icon(d.icon, null) }, label = { Text(d.label) })
                    }
                }
            },
        ) { pad -> content(Modifier.padding(pad)) }
    }
}

private fun NavHostController.navigateTop(route: String) = navigate(route) {
    popUpTo(graph.findStartDestination().id) { saveState = true }
    launchSingleTop = true
    restoreState = true
}
