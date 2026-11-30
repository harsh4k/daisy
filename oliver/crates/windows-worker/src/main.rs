#[cfg(windows)]
mod agent;
#[cfg(windows)]
mod desktop;
#[cfg(windows)]
mod transport;

#[cfg(windows)]
#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    agent::run().await
}

#[cfg(not(windows))]
fn main() {
    eprintln!("The Oliver Windows worker runs in a Windows user session.");
    std::process::exit(1);
}
