package dev.gamesimulation.fc

import org.json.JSONObject

internal data class CatalogGame(
    val id: String, val title: String, val size: Int,
    val gameId: String = "", val coverSha256: String = "", val cheatRevision: String = "",
    val platform: String = "fc", val machine: String = "", val fileName: String = "",
) {
    val playable get() = platform == "fc"
    val platformLabel get() = when {
        playable -> "FC"
        platform == "neogeo" || machine == "neogeo" -> "街机 · Neo Geo"
        platform == "arcade" -> "街机"
        else -> platform.uppercase()
    }
}

private val hashPattern = Regex("[0-9a-f]{64}")
private val gameIdPattern = Regex("[0-9a-f]{32}")
private const val MaxArcadeBytes = 128 * 1024 * 1024

internal fun decodeCatalog(json: String): List<CatalogGame> {
    val list = JSONObject(json).getJSONArray("games")
    return List(list.length()) { index ->
        val item = list.getJSONObject(index)
        val game = CatalogGame(
            item.getString("id"), item.getString("title"), item.getInt("size"),
            item.optString("gameId"), item.optString("coverSha256"), item.optString("cheatRevision"),
            item.optString("platform", "fc"), item.optString("machine"), item.optString("fileName"),
        )
        val sizes = if (game.playable) 16..MaxRomBytes else 1..MaxArcadeBytes
        require(hashPattern.matches(game.id) && game.size in sizes) { "云端游戏目录无效" }
        require(game.gameId.isEmpty() || gameIdPattern.matches(game.gameId)) { "云端游戏 ID 无效" }
        require(listOf(game.coverSha256, game.cheatRevision).all { it.isEmpty() || hashPattern.matches(it) }) {
            "云端游戏资源版本无效"
        }
        game
    }.distinctBy { it.id }
}

private val arcadePlatforms = setOf("arcade", "neogeo")
private val spaces = Regex("""[\s　]+""")

internal fun List<CatalogGame>.searchCatalog(query: String): List<CatalogGame> {
    if (query.isBlank()) return filter { it.playable }
    val terms = query.trim().split(spaces)
    return filter { game ->
        terms.all { term ->
            game.title.contains(term, ignoreCase = true) || game.fileName.contains(term, ignoreCase = true) ||
                game.platformLabel.contains(term, ignoreCase = true) || game.platform.equals(term, ignoreCase = true) ||
                game.machine.equals(term, ignoreCase = true) ||
                (game.platform in arcadePlatforms && term.equals("ARC", ignoreCase = true))
        }
    }
}
