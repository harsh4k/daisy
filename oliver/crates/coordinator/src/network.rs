use std::{
    env, fs,
    io,
    net::{IpAddr, Ipv4Addr, SocketAddr},
    sync::Arc,
    time::Duration,
};

use axum::serve::Listener;
use rustls::{
    ServerConfig,
    pki_types::{CertificateDer, PrivateKeyDer, pem::PemObject},
};
use tokio::{
    net::{TcpListener, TcpStream},
    task::JoinSet,
    time::{sleep, timeout},
};
use tokio_rustls::{TlsAcceptor, server::TlsStream};
use tonic::transport::Identity;

pub struct Network {
    pub http: SocketAddr,
    pub worker: Option<SocketAddr>,
    pub tls: Option<TlsMaterial>,
}

impl Network {
    pub fn from_env() -> io::Result<Self> {
        let bind = setting("OLIVER_BIND_IP")?;
        let cert = setting("OLIVER_TLS_CERT_FILE")?;
        let key = setting("OLIVER_TLS_KEY_FILE")?;
        match (bind, cert, key) {
            (None, None, None) => {
                let ip = IpAddr::V4(Ipv4Addr::LOCALHOST);
                Ok(Self {
                    http: (ip, port("OLIVER_LOCAL_PORT")?.unwrap_or(17880)).into(),
                    worker: port("OLIVER_LOCAL_WORKER_PORT")?.map(|port| (ip, port).into()),
                    tls: None,
                })
            }
            (Some(address), Some(cert), Some(key)) => {
                let ip: IpAddr = address
                    .parse()
                    .map_err(|_| io::Error::other("OLIVER_BIND_IP must be an IP address"))?;
                if !private_bind(ip) {
                    return Err(io::Error::other(
                        "Use a loopback or a tailnet address for TLS",
                    ));
                }
                if setting("OLIVER_LOCAL_WORKER_PORT")?.is_some()
                    || setting("OLIVER_LOCAL_PORT")?.is_some()
                {
                    return Err(io::Error::other(
                        "Do not configure plaintext listeners in TLS mode",
                    ));
                }
                Ok(Self {
                    http: (ip, port("OLIVER_HTTPS_PORT")?.unwrap_or(443)).into(),
                    worker: Some((ip, port("OLIVER_WORKER_TLS_PORT")?.unwrap_or(8443)).into()),
                    tls: Some(TlsMaterial::load(&cert, &key)?),
                })
            }
            _ => Err(io::Error::other(
                "Configure OLIVER_BIND_IP, OLIVER_TLS_CERT_FILE and OLIVER_TLS_KEY_FILE together",
            )),
        }
    }
}

pub struct TlsMaterial {
    cert: Vec<u8>,
    key: Vec<u8>,
    acceptor: TlsAcceptor,
}

impl TlsMaterial {
    fn load(cert_file: &str, key_file: &str) -> io::Result<Self> {
        let cert = fs::read(cert_file)?;
        let key = fs::read(key_file)?;
        let chain = CertificateDer::pem_slice_iter(&cert)
            .collect::<Result<Vec<_>, _>>()
            .map_err(io::Error::other)?;
        let private_key = PrivateKeyDer::from_pem_slice(&key).map_err(io::Error::other)?;
        let mut config =
            ServerConfig::builder_with_provider(Arc::new(rustls::crypto::ring::default_provider()))
                .with_safe_default_protocol_versions()
                .map_err(io::Error::other)?
                .with_no_client_auth()
                .with_single_cert(chain, private_key)
                .map_err(io::Error::other)?;
        config.alpn_protocols = vec![b"http/1.1".to_vec()];
        Ok(Self {
            cert,
            key,
            acceptor: TlsAcceptor::from(Arc::new(config)),
        })
    }

    pub fn worker_identity(&self) -> Identity {
        Identity::from_pem(&self.cert, &self.key)
    }

    pub fn listener(self, tcp: TcpListener) -> SecuredListener {
        SecuredListener {
            tcp,
            acceptor: self.acceptor,
            in_progress: JoinSet::new(),
        }
    }
}

pub struct SecuredListener {
    tcp: TcpListener,
    acceptor: TlsAcceptor,
    in_progress: JoinSet<Option<(TlsStream<TcpStream>, SocketAddr)>>,
}

impl Listener for SecuredListener {
    type Io = TlsStream<TcpStream>;
    type Addr = SocketAddr;

    async fn accept(&mut self) -> (Self::Io, Self::Addr) {
        loop {
            tokio::select! {
                result = self.in_progress.join_next(), if !self.in_progress.is_empty() => {
                    if let Some(Ok(Some(connection))) = result {
                        return connection;
                    }
                }
                result = self.tcp.accept(), if self.in_progress.len() < 16 => {
                    match result {
                        Ok((stream, address)) => {
                            let tls = self.acceptor.clone();
                            self.in_progress.spawn(async move {
                                let stream = timeout(Duration::from_secs(5), tls.accept(stream)).await.ok()?.ok()?;
                                Some((stream, address))
                            });
                        }
                        Err(error) => {
                            eprintln!("HTTPS accept failed ({:?})", error.kind());
                            sleep(Duration::from_millis(100)).await;
                        }
                    }
                }
            }
        }
    }

    fn local_addr(&self) -> io::Result<Self::Addr> {
        self.tcp.local_addr()
    }
}

fn setting(name: &str) -> io::Result<Option<String>> {
    match env::var(name) {
        Ok(value) if !value.is_empty() => Ok(Some(value)),
        Ok(_) | Err(env::VarError::NotPresent) => Ok(None),
        Err(error) => Err(io::Error::other(error)),
    }
}

fn port(name: &str) -> io::Result<Option<u16>> {
    setting(name)?
        .map(|value| {
            value
                .parse()
                .map_err(|_| io::Error::other(format!("Invalid port in {name}")))
        })
        .transpose()
}

fn private_bind(ip: IpAddr) -> bool {
    ip.is_loopback()
        || match ip {
            IpAddr::V4(ip) => {
                let [a, b, ..] = ip.octets();
                a == 100 && (64..=127).contains(&b)
            }
            IpAddr::V6(ip) => ip.segments()[..3] == [0xfd7a, 0x115c, 0xa1e0],
        }
}

#[cfg(test)]
mod tests {
    use super::private_bind;

    #[test]
    fn allows_only_loopback_and_tailnet_bind_ranges() {
        for address in [
            "127.0.0.1",
            "::1",
            "100.64.0.1",
            "100.127.255.255",
            "fd7a:115c:a1e0::10",
        ] {
            assert!(private_bind(address.parse().unwrap()), "{address}");
        }
        for address in [
            "0.0.0.0",
            "::",
            "100.63.255.255",
            "100.128.0.0",
            "192.168.1.2",
            "8.8.8.8",
            "fd7a:115c:a1e1::10",
        ] {
            assert!(!private_bind(address.parse().unwrap()), "{address}");
        }
    }
}
