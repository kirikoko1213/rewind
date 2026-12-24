"use strict";

const element = (id) => document.getElementById(id);
const form = element("editor");
const field = (name) => form.elements.namedItem(name);
const state = { games: [], selected: null, busy: false, preview: 0, cover: null };
const platformOrder = ["fc", "arcade", "neogeo"];
const platforms = {
  fc: {
    label: "FC / NES",
    romLabel: "NES 文件",
    accept: ".nes,application/octet-stream",
    hint: "FC 的 NES 文件最多 32 MiB",
  },
  arcade: {
    label: "街机 / FBNeo",
    romLabel: "街机 ROM 集（保留原文件名）",
    accept: ".zip,.7z,application/zip,application/x-7z-compressed",
    hint: "上传原始 .zip 或 .7z ROM 集，最多 128 MiB",
  },
  neogeo: {
    label: "Neo Geo",
    romLabel: "Neo Geo ROM 集（保留原文件名）",
    accept: ".zip,.7z,application/zip,application/x-7z-compressed",
    hint: "上传原始 .zip 或 .7z ROM 集（例如 mslug3.zip），最多 128 MiB",
  },
};

async function api(path, options = {}) {
  const response = await fetch(`/admin/api/${path}`, {
    ...options,
    headers: { "X-FC-Admin": "1", ...options.headers },
    credentials: "same-origin",
  });
  const data = await response.json();
  if (!response.ok) throw new Error(data.error || "操作失败");
  return data;
}

function notice(message = "", error = false) {
  const bar = element("notice");
  bar.textContent = message;
  bar.classList.toggle("error", error);
  bar.hidden = !message;
}

function busy(value) {
  state.busy = value;
  for (const input of form.elements) {
    input.disabled = value || (input === field("platform") && !!state.selected);
  }
  element("create").disabled = value;
  element("refresh").disabled = value;
  for (const button of element("games").querySelectorAll("button")) button.disabled = value;
}

function coverURL(game) {
  return `/admin/api/games/${game.gameId}/cover?v=${game.coverSha256}`;
}

function formatBytes(size) {
  return size >= 1048576 ? `${(size / 1048576).toFixed(2)} MiB` : `${size} 字节`;
}

function renderList() {
  const query = element("search").value.trim().toLocaleLowerCase();
  const list = element("games");
  list.replaceChildren();
  const shown = state.games.filter((game) => game.title.toLocaleLowerCase().includes(query));
  const empty = element("empty");
  empty.textContent = query ? "没有匹配的游戏" : "游戏库为空";
  empty.hidden = shown.length > 0;
  for (const key of platformOrder) {
    const group = shown.filter((game) => (game.platform || "fc") === key);
    if (!group.length) continue;
    const heading = document.createElement("li");
    heading.className = "platform-heading";
    heading.textContent = `${platforms[key].label} · ${group.length}`;
    list.append(heading);
    for (const game of group) {
      const li = document.createElement("li");
      const button = document.createElement("button");
      button.type = "button";
      button.disabled = state.busy;
      if (state.selected?.gameId === game.gameId) button.setAttribute("aria-current", "true");
      const thumbnail = game.coverSha256 ? document.createElement("img") : document.createElement("div");
      if (game.coverSha256) {
        thumbnail.src = coverURL(game);
        thumbnail.alt = "";
        thumbnail.addEventListener("error", () => {
          const placeholder = document.createElement("div");
          placeholder.className = "thumbnail";
          thumbnail.replaceWith(placeholder);
        });
      } else thumbnail.className = "thumbnail";
      const title = document.createElement("span");
      title.textContent = game.title;
      const status = document.createElement("span");
      status.className = game.published ? "status live" : "status";
      status.textContent = game.published ? "已发布" : "草稿";
      button.append(thumbnail, title, status);
      button.addEventListener("click", () => select(game));
      li.append(button);
      list.append(li);
    }
  }
}

function updateCover() {
  if (state.cover) URL.revokeObjectURL(state.cover);
  const file = field("cover").files[0];
  state.cover = file ? URL.createObjectURL(file) : null;
  const game = state.selected;
  const url = state.cover || (game?.coverSha256 ? coverURL(game) : "");
  const image = element("cover-preview");
  image.hidden = !url;
  if (url) image.src = url;
  else image.removeAttribute("src");
}

function select(game) {
  state.selected = game;
  state.preview++;
  form.reset();
  field("title").value = game?.title || "";
  field("platform").value = game?.platform || "fc";
  field("platform").disabled = !!game;
  element("editor-title").textContent = game ? "编辑游戏" : "新建游戏";
  const status = element("game-status");
  status.hidden = !game;
  status.classList.toggle("live", !!game?.published);
  status.textContent = game?.published ? "已发布" : "草稿";
  element("unpublish").hidden = !game?.published;
  element("delete").hidden = !game;
  element("cht-info").textContent = game?.cheatCount
    ? `已保存 ${game.cheatCount} 项，新文件会更新当前版本的配置`
    : "可选，支持 .cht 文件";
  element("cheat-preview").hidden = true;
  syncPlatformEditor();
  updateCover();
  renderList();
}

function syncPlatformEditor() {
  const key = state.selected?.platform || field("platform").value || "fc";
  const platform = platforms[key] || platforms.fc;
  const game = state.selected;
  element("rom-label").textContent = platform.romLabel;
  field("rom").accept = platform.accept;
  element("rom-info").textContent = game?.romSha256
    ? `已上传 · ${formatBytes(game.size)} · ${game.romSha256.slice(0, 12)}`
    : platform.hint;
  element("bios-file").hidden = key !== "neogeo";
  if (key !== "neogeo") field("bios").value = "";
  element("bios-info").textContent = game?.biosSha256
    ? `已配置 · ${formatBytes(game.biosSize)} · ${game.biosSha256.slice(0, 12)}`
    : "发布 Neo Geo 游戏前必须上传 neogeo.zip，最多 8 MiB";
  element("cheat-file").hidden = key !== "fc";
  if (key !== "fc") {
    field("cht").value = "";
    element("cheat-preview").hidden = true;
  }
}

async function refresh(id = state.selected?.gameId) {
  const data = await api("games");
  state.games = data.games;
  select(state.games.find((game) => game.gameId === id) || null);
}

field("cover").addEventListener("change", updateCover);
field("platform").addEventListener("change", syncPlatformEditor);
element("cover-preview").addEventListener("error", () => { element("cover-preview").hidden = true; });
field("cht").addEventListener("change", async () => {
  const revision = ++state.preview;
  const file = field("cht").files[0];
  const preview = element("cheat-preview");
  preview.hidden = true;
  notice();
  if (!file) return;
  try {
    const parsed = await api("cheats/preview", { method: "POST", body: file });
    if (revision !== state.preview) return;
    element("cheat-summary").textContent = `识别 ${parsed.entries.length} 项，跳过 ${parsed.skipped} 行`;
    element("cheat-game").textContent = parsed.gameName ? `文件标注：${parsed.gameName}` : "";
    const list = element("cheat-entries");
    list.replaceChildren();
    for (const entry of parsed.entries) {
      const item = document.createElement("li");
      item.textContent = entry.title;
      list.append(item);
    }
    preview.hidden = false;
    preview.open = true;
  } catch (error) {
    if (revision === state.preview) notice(error.message, true);
  }
});

form.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (state.busy) return;
  const action = event.submitter?.value || "save";
  const data = new FormData(form);
  data.set("action", action);
  if (state.selected) {
    data.set("id", state.selected.gameId);
    data.set("revision", state.selected.revision);
    data.set("platform", state.selected.platform || "fc");
  }
  for (const key of ["rom", "bios", "cover", "cht"]) {
    if (!field(key).files.length) data.delete(key);
  }
  busy(true);
  notice("正在保存游戏…");
  try {
    const result = await api("games", { method: "POST", body: data });
    await refresh(result.gameId);
    notice({ save: "游戏已保存", publish: "游戏已发布", unpublish: "游戏已下架" }[action]);
  } catch (error) {
    notice(error.message, true);
  } finally {
    busy(false);
  }
});

element("create").addEventListener("click", () => { select(null); notice(); field("title").focus(); });
element("refresh").addEventListener("click", () => loadCatalog());
element("search").addEventListener("input", renderList);
element("delete").addEventListener("click", async () => {
  if (state.busy || !state.selected) return;
  const game = state.selected;
  if (!confirm(`确定删除「${game.title}」吗？\n将同时删除该游戏的 ROM 和封面等 OSS 文件，且无法恢复。`)) return;
  busy(true);
  notice("正在删除游戏和对应的 OSS 文件…");
  try {
    await api(`games/${game.gameId}?revision=${game.revision}`, { method: "DELETE" });
    await refresh("");
    notice("游戏已删除，对应的 OSS 文件已同步删除");
  } catch (error) {
    notice(error.message, true);
  } finally {
    busy(false);
  }
});

async function loadCatalog() {
  busy(true);
  notice();
  try {
    await refresh();
  } catch (error) {
    notice(error.message, true);
  } finally {
    busy(false);
  }
}

loadCatalog();
