package io.github.usbpcgpubridge

import android.os.Bundle
import android.view.KeyEvent
import android.view.MotionEvent
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.material3.windowsizeclass.ExperimentalMaterial3WindowSizeClassApi
import androidx.compose.material3.windowsizeclass.calculateWindowSizeClass
import io.github.usbpcgpubridge.ui.BridgeAppUi
import io.github.usbpcgpubridge.ui.BridgeViewModel

class MainActivity : ComponentActivity() {
    private val vm: BridgeViewModel by viewModels()

    @OptIn(ExperimentalMaterial3WindowSizeClassApi::class)
    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)
        setContent { BridgeAppUi(vm, calculateWindowSizeClass(this)) }
    }

    // Physical controllers / keyboards are routed before Compose sees them so
    // that D-pad and A/B don't also move UI focus while streaming.
    override fun dispatchKeyEvent(event: KeyEvent): Boolean =
        (isStreaming() && vm.onKeyEvent(event)) || super.dispatchKeyEvent(event)

    override fun dispatchGenericMotionEvent(ev: MotionEvent): Boolean =
        (isStreaming() && vm.onGenericMotion(ev)) || super.dispatchGenericMotionEvent(ev)

    private fun isStreaming() = vm.session.value.config != null && vm.streamVisible
}
