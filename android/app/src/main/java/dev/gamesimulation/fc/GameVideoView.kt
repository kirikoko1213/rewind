package dev.gamesimulation.fc

import android.content.Context
import android.graphics.Bitmap
import android.opengl.GLES20.*
import android.opengl.GLSurfaceView
import android.opengl.GLUtils
import java.nio.ByteBuffer
import java.nio.ByteOrder
import javax.microedition.khronos.egl.EGLConfig
import javax.microedition.khronos.opengles.GL10

internal class GameVideoView(context: Context, private val frames: FrameRenderer) : GLSurfaceView(context) {
    private val renderer = VideoRenderer()

    init {
        setEGLContextClientVersion(2)
        setRenderer(renderer)
        renderMode = RENDERMODE_WHEN_DIRTY
        holder.setFixedSize(FrameWidth, FrameHeight)
    }

    fun select(filter: VideoFilter) {
        if (renderer.filter == filter) return
        renderer.filter = filter
        // Preserve the original system scaling path when filters are off.
        if (filter == VideoFilter.Original) holder.setFixedSize(FrameWidth, FrameHeight)
        else holder.setSizeFromLayout()
        requestRender()
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        frames.attach(this)
        requestRender()
    }

    override fun onDetachedFromWindow() {
        frames.detach(this)
        super.onDetachedFromWindow()
    }

    private inner class VideoRenderer : Renderer {
        @Volatile var filter = VideoFilter.Original
        private val vertices = ByteBuffer.allocateDirect(8 * 4).order(ByteOrder.nativeOrder()).asFloatBuffer()
            .apply { put(floatArrayOf(-1f, -1f, 1f, -1f, -1f, 1f, 1f, 1f)); rewind() }
        private val source by lazy { IntArray(FrameWidth * FrameHeight) }
        private val scaled by lazy { ByteBuffer.allocateDirect(FrameWidth * FrameHeight * 16 * 4) }
        private var textureWidth = 0
        private var crt = 0
        private var swapChannels = 0

        override fun onSurfaceCreated(gl: GL10, config: EGLConfig) {
            val program = glCreateProgram()
            fun attachShader(type: Int, code: String) {
                val shader = glCreateShader(type)
                glShaderSource(shader, code)
                glCompileShader(shader)
                val status = IntArray(1)
                glGetShaderiv(shader, GL_COMPILE_STATUS, status, 0)
                check(status[0] != 0) { glGetShaderInfoLog(shader) }
                glAttachShader(program, shader)
                glDeleteShader(shader)
            }
            attachShader(GL_VERTEX_SHADER, VertexShader)
            attachShader(GL_FRAGMENT_SHADER, FragmentShader)
            glBindAttribLocation(program, 0, "position")
            glLinkProgram(program)
            val status = IntArray(1)
            glGetProgramiv(program, GL_LINK_STATUS, status, 0)
            check(status[0] != 0) { glGetProgramInfoLog(program) }
            glUseProgram(program)
            glEnableVertexAttribArray(0)
            glVertexAttribPointer(0, 2, GL_FLOAT, false, 0, vertices)
            crt = glGetUniformLocation(program, "crt")
            swapChannels = glGetUniformLocation(program, "swapChannels")
            val textures = IntArray(1)
            glGenTextures(1, textures, 0)
            glBindTexture(GL_TEXTURE_2D, textures[0])
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE)
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE)
            textureWidth = 0
        }

        override fun onSurfaceChanged(gl: GL10, width: Int, height: Int) {
            glViewport(0, 0, width, height)
        }

        override fun onDrawFrame(gl: GL10) {
            glClear(GL_COLOR_BUFFER_BIT)
            frames.draw(this@GameVideoView) { draw(it, filter) }
        }

        private fun draw(frame: Bitmap, mode: VideoFilter) {
            val enlarged = mode == VideoFilter.Xbrz && upscale(frame)
            val factor = if (enlarged) 4 else 1
            val width = FrameWidth * factor
            val height = FrameHeight * factor
            if (textureWidth != width) {
                glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA, width, height, 0, GL_RGBA, GL_UNSIGNED_BYTE, null)
                textureWidth = width
            }
            if (enlarged) {
                glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, scaled)
            } else {
                GLUtils.texSubImage2D(GL_TEXTURE_2D, 0, 0, 0, frame)
            }
            val sampling = if (mode == VideoFilter.Pixel) GL_NEAREST else GL_LINEAR
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, sampling)
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, sampling)
            glUniform1i(crt, if (mode == VideoFilter.Crt) 1 else 0)
            glUniform1i(swapChannels, if (enlarged) 1 else 0)
            glDrawArrays(GL_TRIANGLE_STRIP, 0, 4)
        }

        private fun upscale(frame: Bitmap): Boolean {
            frame.getPixels(source, 0, FrameWidth, 0, 0, FrameWidth, FrameHeight)
            return NativeCore.scale4x(source, FrameWidth, FrameHeight, scaled)
        }
    }
}

private const val VertexShader = """
attribute vec2 position;
varying mediump vec2 uv;
void main() {
    gl_Position = vec4(position, 0.0, 1.0);
    uv = vec2(position.x, -position.y) * 0.5 + 0.5;
}
"""

private const val FragmentShader = """
precision mediump float;
varying mediump vec2 uv;
uniform sampler2D frame;
uniform bool crt;
uniform bool swapChannels;
void main() {
    vec3 color = texture2D(frame, uv).rgb;
    if (swapChannels) color = color.bgr;
    if (crt) {
        float row = fract(uv.y * $FrameHeight.0) - 0.5;
        vec2 edge = uv - 0.5;
        float beam = 1.08 - 1.25 * row * row;
        color *= beam * (1.0 - 0.33 * dot(edge, edge));
    }
    gl_FragColor = vec4(color, 1.0);
}
"""
