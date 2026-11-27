//! Transport seam: the UDP datagram socket str0m drives.
//!
//! Async so the sans-IO engine can `tokio::select!` on inbound datagrams against
//! its own timeout without busy-polling. `#[allow(async_fn_in_trait)]` keeps the
//! engine generic over `T: Transport` with static dispatch (no boxing).

use super::{Result, RtcError};
use std::net::SocketAddr;

/// A bidirectional UDP datagram transport.
#[allow(async_fn_in_trait)]
pub trait Transport: Send {
    fn local_addr(&self) -> Result<SocketAddr>;
    async fn send_to(&self, buf: &[u8], dst: SocketAddr) -> Result<()>;
    /// Await the next inbound datagram into `buf`; returns (len, source).
    async fn recv(&self, buf: &mut [u8]) -> Result<(usize, SocketAddr)>;
}

/// Real UDP socket adapter over tokio, bound to a caller-chosen local address.
pub struct UdpTransport {
    socket: tokio::net::UdpSocket,
}

impl UdpTransport {
    /// Bind to `addr` (use the route-toward-internet LAN IP with port 0 so the
    /// host ICE candidate is reachable on the LAN — see the Phase-0 findings).
    pub async fn bind(addr: SocketAddr) -> Result<Self> {
        let socket = tokio::net::UdpSocket::bind(addr)
            .await
            .map_err(|e| RtcError::Transport(e.to_string()))?;
        // SPIKE (throwaway): Windows gives a UDP socket 64 KB of receive buffer, about
        // 20 ms of a 26 Mbit/s stream. KITE_SPIKE_RCVBUF=<bytes> overrides (0 = leave).
        let want: usize = std::env::var("KITE_SPIKE_RCVBUF")
            .ok()
            .and_then(|v| v.parse().ok())
            .unwrap_or(4 << 20);
        let sock = socket2::SockRef::from(&socket);
        let before = sock.recv_buffer_size().unwrap_or(0);
        if want > 0 {
            let _ = sock.set_recv_buffer_size(want);
        }
        eprintln!(
            "[spike] UDP receive buffer: {before} -> {} bytes",
            sock.recv_buffer_size().unwrap_or(0)
        );
        Ok(Self { socket })
    }
}

impl Transport for UdpTransport {
    fn local_addr(&self) -> Result<SocketAddr> {
        self.socket
            .local_addr()
            .map_err(|e| RtcError::Transport(e.to_string()))
    }

    async fn send_to(&self, buf: &[u8], dst: SocketAddr) -> Result<()> {
        self.socket
            .send_to(buf, dst)
            .await
            .map(|_| ())
            .map_err(|e| RtcError::Transport(e.to_string()))
    }

    async fn recv(&self, buf: &mut [u8]) -> Result<(usize, SocketAddr)> {
        // SPIKE (throwaway): on Windows a UDP send to a port nobody listens on yet
        // (an ICE candidate) comes back as WSAECONNRESET on the next receive. It says
        // nothing about this socket, so skip it.
        loop {
            match self.socket.recv_from(buf).await {
                Err(e) if e.kind() == std::io::ErrorKind::ConnectionReset => continue,
                r => return r.map_err(|e| RtcError::Transport(e.to_string())),
            }
        }
    }
}
