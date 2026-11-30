//! The HTTP client every kite-core request goes through.
//!
//! `reqwest::Client::new()` has no timeout, so one stalled connection would hang the
//! caller for good (the app sat on "Checking saved sign-in…" with no way out).

use std::time::Duration;

use reqwest::Client;

/// The whole request, connect included.
const REQUEST_TIMEOUT: Duration = Duration::from_secs(30);
const CONNECT_TIMEOUT: Duration = Duration::from_secs(10);

/// A client whose requests give up after 30 s (10 s to connect).
pub fn client() -> Client {
    client_with(REQUEST_TIMEOUT, CONNECT_TIMEOUT)
}

fn client_with(request: Duration, connect: Duration) -> Client {
    Client::builder()
        .timeout(request)
        .connect_timeout(connect)
        .build()
        // Building only fails if the TLS backend can't initialise; the default
        // client hits the same backend, so this keeps behaviour, minus the timeout.
        .unwrap_or_else(|_| Client::new())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    #[tokio::test]
    async fn a_request_that_never_answers_times_out() {
        // Accepts the connection, never replies.
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let addr = listener.local_addr().unwrap();
        let _hold = tokio::spawn(async move {
            let (_socket, _) = listener.accept().await.unwrap();
            tokio::time::sleep(Duration::from_secs(30)).await;
        });

        let started = Instant::now();
        let result = client_with(Duration::from_millis(300), Duration::from_millis(300))
            .get(format!("http://{addr}/"))
            .send()
            .await;

        let err = result.expect_err("a silent server must not hang the request");
        assert!(err.is_timeout(), "expected a timeout, got {err}");
        assert!(started.elapsed() < Duration::from_secs(5));
    }
}
