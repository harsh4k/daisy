use std::path::Path;

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let schema = Path::new("../../protocol");
    let worker = schema.join("oliver/v1/worker.proto");
    println!("cargo:rerun-if-changed={}", worker.display());
    let mut config = prost_build::Config::new();
    config.protoc_executable(protoc_bin_vendored::protoc_bin_path()?);
    tonic_prost_build::configure().compile_with_config(
        config,
        &[worker],
        &[schema.to_path_buf()],
    )?;
    Ok(())
}
