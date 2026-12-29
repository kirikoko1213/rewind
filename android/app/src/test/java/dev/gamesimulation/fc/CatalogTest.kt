package dev.gamesimulation.fc

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CatalogTest {
    private val catalog = decodeCatalog(
        """{"games":[
            {"id":"${"a".repeat(64)}","title":"星际探险","size":65536},
            {"id":"${"b".repeat(64)}","title":"星际探险 II","platform":"arcade","machine":"neogeo",
             "size":70000000,"fileName":"star2.zip"},
            {"id":"${"c".repeat(64)}","title":"星际赛车","platform":"arcade","size":1024}
        ]}""",
    )

    @Test
    fun blankSearchRestoresPlayableGamesIncludingLegacyFc() {
        assertEquals(listOf(catalog.first()), catalog.searchCatalog("  "))
        assertTrue(catalog.first().playable)
        assertFalse(catalog[1].playable)
    }

    @Test
    fun matchesTitlesAcrossPlatformsAndCombinesTerms() {
        assertEquals(catalog, catalog.searchCatalog("星际"))
        assertEquals(catalog.take(2), catalog.searchCatalog("探险"))
        assertEquals(catalog.drop(1), catalog.searchCatalog("街机"))
        assertEquals(catalog.drop(1), catalog.searchCatalog("ARC"))
        assertEquals(listOf(catalog[1]), catalog.searchCatalog("  Neo Geo　STAR2  "))
        assertTrue(catalog.searchCatalog("FC 赛车").isEmpty())
    }

    @Test(expected = IllegalArgumentException::class)
    fun largeArchivesDoNotRelaxFcSizeLimit() {
        decodeCatalog("""{"games":[{"id":"${"d".repeat(64)}","platform":"fc","size":70000000,"title":"test"}]}""")
    }
}
