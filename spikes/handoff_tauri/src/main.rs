// THROWAWAY: on start, check the test feed and install whatever it offers, logging
// each step to %TEMP%\kite-handoff.log. Same updater plugin Kite 1.x uses.
#![windows_subsystem = "windows"]
use std::io::Write;
use tauri_plugin_updater::UpdaterExt;

fn log(msg: &str) {
    let path = std::env::temp_dir().join("kite-handoff.log");
    if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open(path) {
        let _ = writeln!(f, "{msg}");
    }
}

fn main() {
    tauri::Builder::default()
        .plugin(tauri_plugin_updater::Builder::new().build())
        .setup(|app| {
            let handle = app.handle().clone();
            tauri::async_runtime::spawn(async move {
                log("tauri test app started, checking for update");
                let result = async {
                    match handle.updater()?.check().await? {
                        Some(update) => {
                            log(&format!("update offered: {}", update.version));
                            update.download_and_install(|_, _| {}, || log("downloaded and verified")).await?;
                            log("download_and_install returned");
                        }
                        None => log("no update offered"),
                    }
                    Ok::<_, tauri_plugin_updater::Error>(())
                }
                .await;
                if let Err(e) = result {
                    log(&format!("update FAILED: {e}"));
                }
                handle.exit(0);
            });
            Ok(())
        })
        .run(tauri::generate_context!())
        .expect("run");
}
