package dev.gamesimulation.fc

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Test
import java.nio.charset.Charset

class EmuCheatTest {
    @Test
    fun parsesUtf16MultibyteWritesFromRightHandSide() {
        val source = """
            [$]
            8D3,FF,FF=8D3,FF,FF

            [生命]
            81F,01,00=81F,E7,3;831,E7,3

            [GameInfo]
            Name=测试卡带
            System=FC
        """.trimIndent().replace("\n", "\r\n")
        val result = EmuCheat.parse(byteArrayOf(0xff.toByte(), 0xfe.toByte()) + source.toByteArray(Charsets.UTF_16LE))
        assertEquals("测试卡带", result.gameName)
        assertEquals(0, result.skipped)
        assertEquals("金钱", result.cheats[0].title)
        assertEquals(listOf(CheatWrite(0x8d3, 255), CheatWrite(0x8d4, 255)), result.cheats[0].writes)
        assertEquals(listOf(CheatWrite(0x81f, 231), CheatWrite(0x820, 3),
            CheatWrite(0x831, 231), CheatWrite(0x832, 3)), result.cheats[1].writes)
        result.cheats.forEach { assertFalse(it.enabled) }
    }

    @Test
    fun rejectsWholeInvalidOptionAndKeepsOtherOptions() {
        val source = """
            [属性]
            一档=10,15;FFFF,01
            二档=6010,20
            OFF=6010,0
            三档=10,22
            [GameInfo]
            System=NES
        """.trimIndent().toByteArray(Charset.forName("GB18030"))
        val result = EmuCheat.parse(source)
        assertEquals(1, result.skipped)
        assertEquals(listOf("属性 · 二档", "属性 · 三档"), result.cheats.map { it.title })
        assertEquals(CheatWrite(0x810, 0x20), result.cheats[0].writes.single())
        assertEquals(CheatWrite(0x10, 0x22), result.cheats[1].writes.single())
    }

    @Test
    fun rejectsOtherConsoles() {
        assertThrows(IllegalArgumentException::class.java) {
            EmuCheat.parse("[测试]\nON=10,10\n[GameInfo]\nSystem=SFC".toByteArray())
        }
    }
}
