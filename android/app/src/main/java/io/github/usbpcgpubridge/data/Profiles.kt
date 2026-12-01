package io.github.usbpcgpubridge.data

import android.content.Context
import androidx.room.Dao
import androidx.room.Database
import androidx.room.Entity
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.TypeConverter
import androidx.room.TypeConverters
import androidx.room.Upsert
import io.github.usbpcgpubridge.input.ControllerLayout
import io.github.usbpcgpubridge.protocol.ProtocolJson
import io.github.usbpcgpubridge.protocol.StreamConfig
import kotlinx.coroutines.flow.Flow

/**
 * Per-game client profile. The host owns launch targets; the client stores how
 * it wants to *receive* each game: quality override, orientation, controller
 * layout, gyro, mic. gameId matches HOST_INFO.games[].id; "__default__" is the
 * fallback used when no game-specific profile exists.
 */
@Entity(tableName = "game_profiles")
data class GameProfile(
    @PrimaryKey val gameId: String,
    val displayName: String,
    val config: StreamConfig,
    val layoutId: String = ControllerLayout.Default.id,
    val showVirtualController: Boolean = true,
    val gyroAim: Boolean = false,
    val stickDeadZone: Float = 0.12f,
    val updatedAt: Long = System.currentTimeMillis(),
) {
    companion object { const val DEFAULT_ID = "__default__" }
}

@Entity(tableName = "controller_layouts")
data class LayoutEntity(@PrimaryKey val id: String, val layout: ControllerLayout)

class Converters {
    @TypeConverter fun configToJson(c: StreamConfig): String = ProtocolJson.encodeToString(StreamConfig.serializer(), c)
    @TypeConverter fun jsonToConfig(s: String): StreamConfig = runCatching { ProtocolJson.decodeFromString(StreamConfig.serializer(), s) }.getOrElse { StreamConfig() }
    @TypeConverter fun layoutToJson(l: ControllerLayout): String = ProtocolJson.encodeToString(ControllerLayout.serializer(), l)
    @TypeConverter fun jsonToLayout(s: String): ControllerLayout = runCatching { ProtocolJson.decodeFromString(ControllerLayout.serializer(), s) }.getOrElse { ControllerLayout.Default }
}

@Dao
interface ProfileDao {
    @Query("SELECT * FROM game_profiles ORDER BY displayName") fun observeAll(): Flow<List<GameProfile>>
    @Query("SELECT * FROM game_profiles WHERE gameId = :id") suspend fun get(id: String): GameProfile?
    @Upsert suspend fun upsert(p: GameProfile)
    @Query("DELETE FROM game_profiles WHERE gameId = :id") suspend fun delete(id: String)

    @Query("SELECT * FROM controller_layouts") fun observeLayouts(): Flow<List<LayoutEntity>>
    @Query("SELECT * FROM controller_layouts WHERE id = :id") suspend fun layout(id: String): LayoutEntity?
    @Upsert suspend fun upsertLayout(l: LayoutEntity)
}

@Database(entities = [GameProfile::class, LayoutEntity::class], version = 1, exportSchema = true)
@TypeConverters(Converters::class)
abstract class BridgeDatabase : RoomDatabase() {
    abstract fun profiles(): ProfileDao

    companion object {
        fun create(context: Context): BridgeDatabase =
            Room.databaseBuilder(context, BridgeDatabase::class.java, "bridge.db")
                .fallbackToDestructiveMigrationOnDowngrade()
                .build()
    }
}

/** Resolves the effective profile for a game: specific → default → preset. */
class ProfileRepository(private val dao: ProfileDao) {
    val profiles = dao.observeAll()
    val layouts = dao.observeLayouts()

    suspend fun resolve(gameId: String?, fallback: StreamConfig): GameProfile =
        gameId?.let { dao.get(it) } ?: dao.get(GameProfile.DEFAULT_ID)
            ?: GameProfile(GameProfile.DEFAULT_ID, "Default", fallback)

    suspend fun save(p: GameProfile) = dao.upsert(p.copy(updatedAt = System.currentTimeMillis()))
    suspend fun delete(gameId: String) = dao.delete(gameId)

    suspend fun layout(id: String): ControllerLayout = dao.layout(id)?.layout ?: ControllerLayout.Default
    suspend fun saveLayout(l: ControllerLayout) = dao.upsertLayout(LayoutEntity(l.id, l))
}
