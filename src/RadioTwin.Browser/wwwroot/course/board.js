const vertex = `
attribute vec3 position;
attribute vec3 normal;
attribute vec3 tint;
uniform mat3 view;
uniform vec2 aspect;
uniform float zoom;
uniform float lift;
varying vec3 color;
void main() {
  vec3 p = view * (position + vec3(0.0, 0.0, lift));
  vec3 n = normalize(view * normal);
  vec3 key = normalize(vec3(-0.6, 0.85, 1.1));
  float light = max(dot(n, key), 0.0);
  float edge = pow(1.0 - abs(n.z), 2.0) * 0.11;
  color = tint * (0.57 + 0.47 * light) + vec3(0.08, 0.12, 0.09) * edge;
  float perspective = 2.9 - p.z * 0.53;
  gl_Position = vec4(p.xy * aspect * zoom * 2.65, -p.z * 0.38, perspective);
}`;
const fragment = `
precision mediump float;
varying vec3 color;
void main() { gl_FragColor = vec4(color, 1.0); }`;

function programFor(gl) {
  const program = gl.createProgram();
  for (const [type, source] of [[gl.VERTEX_SHADER, vertex], [gl.FRAGMENT_SHADER, fragment]]) {
    const shader = gl.createShader(type);
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) throw Error(gl.getShaderInfoLog(shader));
    gl.attachShader(program, shader);
    gl.deleteShader(shader);
  }
  gl.linkProgram(program);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw Error(gl.getProgramInfoLog(program));
  return program;
}

export async function mountBoard(canvas) {
  const gl = canvas.getContext("webgl", { antialias: true, alpha: true });
  if (!gl) {
    canvas.tabIndex = -1;
    document.querySelector(".visual-tools").hidden = true;
    return;
  }
  const response = await fetch("assets/board.bin.gz");
  if (!response.ok) throw Error("Модель недоступна");
  const stream = response.body.pipeThrough(new DecompressionStream("gzip"));
  const binary = await new Response(stream).arrayBuffer();
  const sizes = new Uint32Array(binary, 0, 4);
  const program = programFor(gl);
  gl.useProgram(program);
  gl.enable(gl.DEPTH_TEST);
  gl.clearColor(0, 0, 0, 0);
  const attr = ["position", "normal", "tint"].map(name => gl.getAttribLocation(program, name));
  const uniforms = Object.fromEntries(["view", "aspect", "zoom", "lift"].map(n => [n, gl.getUniformLocation(program, n)]));
  let offset = 16;
  const groups = Array.from(sizes, size => {
    const buffer = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(binary, offset, size * 9), gl.STATIC_DRAW);
    offset += size * 36;
    return { buffer, size };
  });
  const initial = { tilt: 0.42, yaw: -0.32, zoom: 1.00 };
  let { tilt, yaw, zoom } = initial;
  let mode = "assembly", queued = false, pointer = null;
  const buttons = [...document.querySelectorAll("[data-mode]")];
  function draw() {
    queued = false;
    if (!canvas.clientWidth || !canvas.clientHeight) return;
    const density = Math.min(window.devicePixelRatio || 1, 1.8);
    const w = Math.round(canvas.clientWidth * density);
    const h = Math.round(canvas.clientHeight * density);
    if (canvas.width !== w || canvas.height !== h) {
      canvas.width = w; canvas.height = h;
    }
    gl.viewport(0, 0, w, h);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    const c = Math.cos(yaw), s = Math.sin(yaw), u = Math.cos(tilt), v = Math.sin(tilt);
    gl.uniformMatrix3fv(uniforms.view, false, [c, s*u, s*v, -s, c*u, c*v, 0, -v, u]);
    const scale = Math.min(w, h);
    gl.uniform2f(uniforms.aspect, scale / w, scale / h);
    gl.uniform1f(uniforms.zoom, mode === "layers" ? zoom * 0.79 : zoom);
    groups.forEach(({buffer, size}, i) => {
      if (mode === "bare" && i === 3) return;
      gl.uniform1f(uniforms.lift, mode === "layers" ? [-0.60, -0.20, 0.24, 0.60][i] : 0);
      gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
      attr.forEach((location, j) => {
        gl.enableVertexAttribArray(location);
        gl.vertexAttribPointer(location, 3, gl.FLOAT, false, 36, j * 12);
      });
      gl.drawArrays(gl.TRIANGLES, 0, size);
    });
  }
  function refresh() {
    if (!queued) {
      queued = true;
      requestAnimationFrame(draw);
    }
  }
  function setZoom(next) { zoom = Math.min(2.65, Math.max(0.62, next)); refresh(); }
  function setTilt(next) { tilt = Math.min(2.85, Math.max(-2.85, next)); }
  canvas.addEventListener("pointerdown", (event) => {
    if (pointer || event.button !== 0) return;
    pointer = { id: event.pointerId, x: event.clientX, y: event.clientY };
    canvas.setPointerCapture(event.pointerId);
  });
  canvas.addEventListener("pointermove", (event) => {
    if (pointer?.id !== event.pointerId) return;
    yaw += (event.clientX - pointer.x) * 0.012;
    setTilt(tilt + (event.clientY - pointer.y) * 0.012);
    pointer.x = event.clientX;
    pointer.y = event.clientY;
    refresh();
  });
  canvas.addEventListener("lostpointercapture", () => { pointer = null; });
  canvas.addEventListener("wheel", event => {
    if (document.activeElement !== canvas) return;
    event.preventDefault();
    setZoom(zoom * Math.exp(-event.deltaY * 0.0012));
  }, { passive: false });
  canvas.addEventListener("keydown", event => {
    switch (event.key) {
      case "ArrowLeft": yaw -= 0.13; break;
      case "ArrowRight": yaw += 0.13; break;
      case "ArrowUp": setTilt(tilt - 0.13); break;
      case "ArrowDown": setTilt(tilt + 0.13); break;
      case "+": case "=": setZoom(zoom * 1.1); break;
      case "-": setZoom(zoom / 1.1); break;
      default: return;
    }
    event.preventDefault();
    refresh();
  });
  buttons.forEach(button => button.addEventListener("click", () => {
    mode = button.dataset.mode;
    buttons.forEach(item => item.setAttribute("aria-pressed", String(button === item)));
    if (mode === "layers") tilt = 0.83;
    refresh();
  }));
  document.getElementById("reset-view").addEventListener("click", () => {
    ({ tilt, yaw, zoom } = initial);
    refresh();
  });
  canvas.addEventListener("webglcontextlost", () => {
    canvas.parentElement.classList.remove("is-live");
    canvas.tabIndex = -1;
    document.querySelector(".visual-tools").hidden = true;
  });
  new ResizeObserver(refresh).observe(canvas);
  canvas.parentElement.classList.add("is-live");
  refresh();
}
