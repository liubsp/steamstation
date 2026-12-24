fn main() {
    println!("cargo:rerun-if-changed=assets");
    let part = |key: &str| std::env::var(key).expect("Cargo sets the package version");
    let version_number = format!(
        "VERSION_NUMBER={},{},{},0",
        part("CARGO_PKG_VERSION_MAJOR"),
        part("CARGO_PKG_VERSION_MINOR"),
        part("CARGO_PKG_VERSION_PATCH")
    );
    let version_text = format!("VERSION_TEXT={}", part("CARGO_PKG_VERSION"));
    embed_resource::compile_for(
        "assets/steamstation.rc",
        ["SteamStation"],
        [version_number, version_text],
    )
    .manifest_required()
    .expect("failed to compile the app's resources");
}
