use std::{env, io, time::Duration};

use tonic::transport::{Certificate, ClientTlsConfig, Endpoint};

pub fn worker_endpoint(deadline: Duration) -> Result<Endpoint, Box<dyn std::error::Error>> {
    let url = match env::var("OLIVER_WORKER_URL") {
        Ok(value) if !value.is_empty() => Some(value),
        Ok(_) | Err(env::VarError::NotPresent) => None,
        Err(error) => return Err(error.into()),
    };
    if let Some(url) = url {
        let endpoint = Endpoint::from_shared(url)
            .map_err(|_| io::Error::other("Invalid OLIVER_WORKER_URL"))?;
        let uri = endpoint.uri();
        if uri.scheme_str() != Some("https")
            || uri.path() != "/"
            || uri.query().is_some()
            || uri
                .authority()
                .is_none_or(|authority| authority.as_str().contains('@'))
        {
            return Err(io::Error::other("OLIVER_WORKER_URL must be an HTTPS origin").into());
        }
        let tls = if let Some(path) = env::var_os("OLIVER_WORKER_CA_FILE") {
            if !matches!(
                uri.host(),
                Some("127.0.0.1" | "localhost" | "[::1]" | "::1")
            ) {
                return Err(
                    io::Error::other("A fixture CA can only be used with loopback TLS").into(),
                );
            }
            ClientTlsConfig::new().ca_certificate(Certificate::from_pem(std::fs::read(path)?))
        } else {
            ClientTlsConfig::new().with_native_roots()
        };
        return Ok(endpoint.connect_timeout(deadline).tls_config(tls)?);
    }
    let port = match env::var("OLIVER_LOCAL_WORKER_PORT") {
        Ok(port) if !port.is_empty() => port.parse::<u16>()?,
        Ok(_) | Err(env::VarError::NotPresent) => 17881,
        Err(error) => return Err(error.into()),
    };
    Ok(Endpoint::from_shared(format!("http://127.0.0.1:{port}"))?.connect_timeout(deadline))
}
