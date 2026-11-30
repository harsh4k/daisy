mod support;

use support::Server;

#[test]
fn coordinator_starts_on_loopback_and_reports_unconfigured_storage() {
    let server = Server::start(None);
    server.assert_get("/healthz", "200 OK", "ok\n");
    server.assert_get(
        "/readyz",
        "503 Service Unavailable",
        "task storage unavailable\n",
    );
}
