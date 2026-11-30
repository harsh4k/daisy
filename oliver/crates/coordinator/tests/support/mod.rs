use std::{
    io::{BufRead, BufReader, Read, Write},
    net::{IpAddr, Ipv4Addr, SocketAddr, TcpStream},
    process::{Child, Command, Stdio},
    sync::mpsc,
    thread,
    time::Duration,
};

const TIMEOUT: Duration = Duration::from_secs(5);

pub struct Server {
    child: Child,
    address: SocketAddr,
}

impl Drop for Server {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

impl Server {
    pub fn start(database_url: Option<&str>) -> Self {
        let mut command = Command::new(env!("CARGO_BIN_EXE_oliver-coordinator"));
        command.env("OLIVER_LOCAL_PORT", "0").stdout(Stdio::piped());
        match database_url {
            Some(url) => command.env("OLIVER_DATABASE_URL", url),
            None => command.env_remove("OLIVER_DATABASE_URL"),
        };
        let child = command.spawn().unwrap();
        let mut server = Self {
            child,
            address: (Ipv4Addr::LOCALHOST, 0).into(),
        };
        let stdout = server.child.stdout.take().unwrap();
        let (send, receive) = mpsc::channel();
        thread::spawn(move || {
            let mut banner = String::new();
            let read = BufReader::new(stdout).read_line(&mut banner);
            let _ = send.send(read.map(|_| banner));
        });
        let banner = receive.recv_timeout(TIMEOUT).unwrap().unwrap();
        server.address = banner
            .trim()
            .strip_prefix("Oliver listening on ")
            .unwrap()
            .parse()
            .unwrap();
        assert_eq!(server.address.ip(), IpAddr::V4(Ipv4Addr::LOCALHOST));
        server
    }

    pub fn assert_get(&self, path: &str, status: &str, body: &str) {
        let response = self.request("GET", path, None, "");
        assert!(response.0.starts_with(&format!("HTTP/1.1 {status}\r\n")));
        assert_eq!(response.1, body);
    }

    pub fn request(
        &self,
        method: &str,
        path: &str,
        token: Option<&str>,
        body: &str,
    ) -> (String, String) {
        let mut client = TcpStream::connect_timeout(&self.address, TIMEOUT).unwrap();
        client.set_read_timeout(Some(TIMEOUT)).unwrap();
        client.set_write_timeout(Some(TIMEOUT)).unwrap();
        write!(
            client,
            "{method} {path} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n"
        )
        .unwrap();
        if let Some(token) = token {
            write!(client, "Authorization: Bearer {token}\r\n").unwrap();
        }
        write!(
            client,
            "Content-Type: application/json\r\nContent-Length: {}\r\n\r\n{body}",
            body.len()
        )
        .unwrap();
        let mut response = String::new();
        client.read_to_string(&mut response).unwrap();
        let (headers, body) = response.split_once("\r\n\r\n").unwrap();
        (headers.to_owned() + "\r\n", body.to_owned())
    }
}
