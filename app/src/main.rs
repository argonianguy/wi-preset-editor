// WI Preset Editor as a desktop app: the same index.html in a native window, with native file access.
//
// The binary contains only the editor. On first start the user picks two folders (remembered in
// ~/.config/wi-preset-editor/config.json):
//   models  - exported game assets (catalog.json, body .glb, textures, hair); read-only
//   presets - preset JSONs; read and write (only *.json files directly inside it)
// Every file access is checked against those two folders.
// Model files are served to the page through the custom scheme "wifs" (the page builds the URL with
// convertFileSrc: wifs://localhost/<path> on Linux, http://wifs.localhost/<path> on Windows), so large meshes and
// textures don't go through JSON. Runs on Linux (WebKitGTK) and Windows (WebView2).
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::Mutex;
use std::time::UNIX_EPOCH;
use tauri::http::{Response, StatusCode};
use tauri::{AppHandle, Manager, State};
use tauri_plugin_dialog::DialogExt;

#[derive(Serialize, Deserialize, Clone, Default)]
struct Config {
    models: String,
    presets: String,
}

struct AppState(Mutex<Option<Config>>, Mutex<HashSet<PathBuf>>);   // config; files picked in a native dialog

#[derive(Serialize)]
struct Entry {
    name: String,
    dir: bool,
    mtime: u64,
    size: u64,
}

fn config_path() -> PathBuf {
    dirs::config_dir().unwrap_or_else(|| PathBuf::from(".")).join("wi-preset-editor").join("config.json")
}

fn load_config() -> Option<Config> {
    let text = fs::read_to_string(config_path()).ok()?;
    let c: Config = serde_json::from_str(&text).ok()?;
    (Path::new(&c.models).is_dir() && Path::new(&c.presets).is_dir()).then_some(c)
}

/// `p` resolved, and inside one of the configured folders (`write`: only the presets folder), or a file the user
/// picked in a native Open / Save dialog (read and write).
fn allowed(state: &State<AppState>, p: &str, write: bool) -> Result<PathBuf, String> {
    let path = PathBuf::from(p);
    if state.1.lock().unwrap().contains(&path) {
        return Ok(path);
    }
    let cfg = state.0.lock().unwrap().clone().ok_or("no folders configured")?;
    // canonicalize the existing part (a file being created doesn't exist yet: check its parent)
    let probe = if path.exists() { path.clone() } else { path.parent().ok_or("bad path")?.to_path_buf() };
    let real = fs::canonicalize(&probe).map_err(|e| format!("{p}: {e}"))?;
    let roots: Vec<&String> = if write { vec![&cfg.presets] } else { vec![&cfg.models, &cfg.presets] };
    for r in roots {
        if let Ok(root) = fs::canonicalize(r) {
            if real.starts_with(&root) {
                return Ok(path);
            }
        }
    }
    Err(format!("{p} is outside the configured folders"))
}

#[tauri::command]
fn config_get(state: State<AppState>) -> Option<Config> {
    state.0.lock().unwrap().clone()
}

#[tauri::command]
fn config_set(state: State<AppState>, models: String, presets: String) -> Result<Config, String> {
    if !Path::new(&models).join("catalog.json").is_file() {
        return Err("The models folder needs a catalog.json (run the exporter first).".into());
    }
    if !Path::new(&presets).is_dir() {
        return Err("The presets folder doesn't exist.".into());
    }
    let c = Config { models, presets };
    let p = config_path();
    fs::create_dir_all(p.parent().unwrap()).map_err(|e| e.to_string())?;
    fs::write(&p, serde_json::to_string_pretty(&c).unwrap()).map_err(|e| e.to_string())?;
    *state.0.lock().unwrap() = Some(c.clone());
    Ok(c)
}

#[tauri::command]
fn list_dir(state: State<AppState>, path: String) -> Result<Vec<Entry>, String> {
    let p = allowed(&state, &path, false)?;
    let mut out = Vec::new();
    for e in fs::read_dir(&p).map_err(|e| format!("{path}: {e}"))? {
        let e = e.map_err(|e| e.to_string())?;
        let m = match e.metadata() {
            Ok(m) => m,
            Err(_) => continue,
        };
        let mtime = m.modified().ok().and_then(|t| t.duration_since(UNIX_EPOCH).ok()).map(|d| d.as_millis() as u64).unwrap_or(0);
        out.push(Entry { name: e.file_name().to_string_lossy().into_owned(), dir: m.is_dir(), mtime, size: m.len() });
    }
    Ok(out)
}

/// Steam's own folder and every library listed in its libraryfolders.vdf (native and Flatpak Steam, Windows).
fn steam_libraries() -> Vec<PathBuf> {
    #[cfg(windows)]
    let roots: Vec<PathBuf> = std::env::var_os("ProgramFiles(x86)").map(|p| PathBuf::from(p).join("Steam")).into_iter().collect();
    #[cfg(not(windows))]
    let roots: Vec<PathBuf> = dirs::home_dir().map(|home| vec![home.join(".local/share/Steam"), home.join(".steam/steam"),
        home.join(".var/app/com.valvesoftware.Steam/.local/share/Steam")]).unwrap_or_default();
    let mut libs = Vec::new();
    for r in roots {
        // lines like   "path"   "/run/media/.../SteamLibrary"
        if let Ok(text) = fs::read_to_string(r.join("steamapps/libraryfolders.vdf")) {
            libs.extend(text.lines().filter_map(|l| vdf_value(l, "path")).map(|p| PathBuf::from(p.replace("\\\\", "\\"))));
        }
        libs.insert(0, r);
    }
    libs
}

/// The value in a line of Valve's text format:   "key"   "value"
fn vdf_value<'a>(line: &'a str, key: &str) -> Option<&'a str> {
    let parts: Vec<&str> = line.split('"').collect();
    (parts.len() >= 4 && parts[1] == key).then(|| parts[3])
}

/// The installed build of the game, from Steam's manifest. The exporter writes the same number into the catalog.
#[tauri::command]
fn game_build() -> Option<String> {
    steam_libraries().into_iter().find_map(|l| {
        let text = fs::read_to_string(l.join("steamapps/appmanifest_1943730.acf")).ok()?;
        text.lines().find_map(|l| vdf_value(l, "buildid")).map(String::from)
    })
}

/// The game's own preset folder, if it can be found: %LOCALAPPDATA%\WickedIsland\Saved on Windows; on Linux the
/// same folder inside Proton's prefix (compatdata/1943730) in any Steam library (native or Flatpak Steam).
#[tauri::command]
fn suggest_presets_dir() -> Option<String> {
    let found = |p: PathBuf| p.is_dir().then(|| p.to_string_lossy().into_owned());
    #[cfg(windows)]
    {
        return found(dirs::data_local_dir()?.join("WickedIsland").join("Saved"));
    }
    #[cfg(not(windows))]
    {
        let rel = "steamapps/compatdata/1943730/pfx/drive_c/users/steamuser/AppData/Local/WickedIsland/Saved";
        steam_libraries().into_iter().find_map(|l| found(l.join(rel)))
    }
}

#[tauri::command]
fn write_text(state: State<AppState>, path: String, contents: String) -> Result<(), String> {
    let p = allowed(&state, &path, true)?;
    if p.extension().and_then(|e| e.to_str()).map(|e| e.eq_ignore_ascii_case("json")) != Some(true) {
        return Err("only .json presets can be written".into());
    }
    // write next to it, then rename: a crash mid-write never leaves a half preset
    let tmp = p.with_extension("json.tmp");
    fs::write(&tmp, contents).map_err(|e| e.to_string())?;
    fs::rename(&tmp, &p).map_err(|e| e.to_string())
}

fn grant(state: &State<'_, AppState>, p: Option<tauri_plugin_dialog::FilePath>) -> Option<String> {
    let path = p?.into_path().ok()?;
    state.1.lock().unwrap().insert(path.clone());
    Some(path.to_string_lossy().into_owned())
}

fn start_dir(state: &State<'_, AppState>) -> Option<PathBuf> {
    state.0.lock().unwrap().as_ref().map(|c| PathBuf::from(&c.presets))
}

/// Native Open dialog for a preset anywhere; the picked file becomes readable and writable.
#[tauri::command]
async fn pick_open(app: AppHandle, state: State<'_, AppState>) -> Result<Option<String>, String> {
    let mut d = app.dialog().file().set_title("Open preset").add_filter("Preset", &["json"]);
    if let Some(dir) = start_dir(&state) {
        d = d.set_directory(dir);
    }
    Ok(grant(&state, d.blocking_pick_file()))
}

/// Native Save dialog (it asks about overwriting itself); the picked file becomes writable.
#[tauri::command]
async fn pick_save(app: AppHandle, state: State<'_, AppState>, name: String, dir: Option<String>) -> Result<Option<String>, String> {
    let mut d = app.dialog().file().set_title("Save preset as").add_filter("Preset", &["json"]).set_file_name(&name);
    if let Some(dir) = dir.map(PathBuf::from).filter(|p| p.is_dir()).or_else(|| start_dir(&state)) {
        d = d.set_directory(dir);
    }
    let picked = grant(&state, d.blocking_save_file());
    Ok(picked.map(|p| if p.to_ascii_lowercase().ends_with(".json") { p } else {
        let q = format!("{p}.json");
        state.1.lock().unwrap().insert(PathBuf::from(&q));
        q
    }))
}

/// Shows a folder in the system file manager: the presets folder, the models folder or the game's preset folder.
#[tauri::command]
fn open_folder(state: State<AppState>, path: String) -> Result<(), String> {
    let cfg = state.0.lock().unwrap().clone();
    let ok = cfg.map(|c| path == c.presets || path == c.models).unwrap_or(false) || suggest_presets_dir().as_deref() == Some(path.as_str());
    if !ok || !Path::new(&path).is_dir() {
        return Err("not one of the editor's folders".into());
    }
    #[cfg(windows)]
    let cmd = "explorer";
    #[cfg(target_os = "macos")]
    let cmd = "open";
    #[cfg(all(unix, not(target_os = "macos")))]
    let cmd = "xdg-open";
    std::process::Command::new(cmd).arg(&path).spawn().map(|_| ()).map_err(|e| e.to_string())
}

fn mime(path: &Path) -> &'static str {
    match path.extension().and_then(|e| e.to_str()).map(|e| e.to_ascii_lowercase()).as_deref() {
        Some("json") => "application/json",
        Some("png") => "image/png",
        Some("jpg") | Some("jpeg") => "image/jpeg",
        Some("glb") => "model/gltf-binary",
        _ => "application/octet-stream",
    }
}

fn main() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .manage(AppState(Mutex::new(load_config()), Mutex::new(HashSet::new())))
        .invoke_handler(tauri::generate_handler![config_get, config_set, list_dir, write_text, suggest_presets_dir, game_build, pick_open, pick_save, open_folder])
        .register_uri_scheme_protocol("wifs", |ctx, request| {
            let state = ctx.app_handle().state::<AppState>();
            let raw = request.uri().path().trim_start_matches('/');
            let decoded = percent_encoding::percent_decode_str(raw).decode_utf8_lossy().into_owned();
            // absolute path as the page sent it: "/home/..." on Linux, "C:\..." on Windows
            let path = if cfg!(windows) || decoded.starts_with('/') { decoded } else { format!("/{decoded}") };
            let reply = |code: StatusCode, body: Vec<u8>, ty: &str| {
                Response::builder().status(code).header("Content-Type", ty).header("Access-Control-Allow-Origin", "*")
                    .header("Cache-Control", "no-store").body(body).unwrap()
            };
            match allowed(&state, &path, false) {
                Ok(p) => match fs::read(&p) {
                    Ok(bytes) => reply(StatusCode::OK, bytes, mime(&p)),
                    Err(e) => reply(StatusCode::NOT_FOUND, e.to_string().into_bytes(), "text/plain"),
                },
                Err(e) => reply(StatusCode::FORBIDDEN, e.into_bytes(), "text/plain"),
            }
        })
        .run(tauri::generate_context!())
        .expect("error while running the preset editor");
}
