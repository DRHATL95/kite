//! Minimal STUN (RFC 5389) Binding codec: str0m accepts server-reflexive
//! candidates but does no STUN gathering itself, so the engine asks a STUN
//! server for its public address with these bytes.

use std::net::{IpAddr, Ipv4Addr, Ipv6Addr, SocketAddr};

const COOKIE: [u8; 4] = [0x21, 0x12, 0xa4, 0x42];

/// A Binding Request with no attributes.
pub fn binding_request(txid: [u8; 12]) -> [u8; 20] {
    let mut m = [0u8; 20];
    m[1] = 0x01; // type 0x0001, length 0
    m[4..8].copy_from_slice(&COOKIE);
    m[8..20].copy_from_slice(&txid);
    m
}

/// The mapped address from a Binding Success Response for `txid`, preferring
/// XOR-MAPPED-ADDRESS over MAPPED-ADDRESS. `None` for anything else.
pub fn parse_binding_response(buf: &[u8], txid: &[u8; 12]) -> Option<SocketAddr> {
    let header = buf.get(..20)?;
    if header[..2] != [0x01, 0x01] || header[4..8] != COOKIE || &header[8..20] != txid {
        return None;
    }
    let len = u16::from_be_bytes([header[2], header[3]]) as usize;
    let mut attrs = buf.get(20..20 + len)?;
    let mut mapped = None;
    while attrs.len() >= 4 {
        let kind = u16::from_be_bytes([attrs[0], attrs[1]]);
        let alen = u16::from_be_bytes([attrs[2], attrs[3]]) as usize;
        let value = attrs.get(4..4 + alen)?;
        match kind {
            0x0020 => return decode_address(value, Some(txid)),
            0x0001 if mapped.is_none() => mapped = decode_address(value, None),
            _ => {}
        }
        attrs = attrs
            .get((4 + alen).next_multiple_of(4)..)
            .unwrap_or_default();
    }
    mapped
}

/// Decode a (XOR-)MAPPED-ADDRESS value; `xor` carries the txid for the XOR form.
fn decode_address(v: &[u8], xor: Option<&[u8; 12]>) -> Option<SocketAddr> {
    let mut key = [0u8; 16];
    if let Some(txid) = xor {
        key[..4].copy_from_slice(&COOKIE);
        key[4..].copy_from_slice(txid);
    }
    let port = u16::from_be_bytes([v.get(2)? ^ key[0], v.get(3)? ^ key[1]]);
    let n = match (v.get(1)?, v.len()) {
        (0x01, 8) => 4,
        (0x02, 20) => 16,
        _ => return None,
    };
    let mut a = [0u8; 16];
    for (i, o) in a[..n].iter_mut().enumerate() {
        *o = v[4 + i] ^ key[i];
    }
    let ip = if n == 4 {
        IpAddr::V4(Ipv4Addr::new(a[0], a[1], a[2], a[3]))
    } else {
        IpAddr::V6(Ipv6Addr::from(a))
    };
    Some(SocketAddr::new(ip, port))
}

/// `stun:host[:port][?query]` → (host, port), default port 3478. Brackets are
/// stripped from an IPv6 host. `None` for any other scheme.
pub fn parse_stun_url(url: &str) -> Option<(String, u16)> {
    let rest = url.strip_prefix("stun:")?;
    let rest = rest.split('?').next()?;
    let (host, port) = if let Some(v6) = rest.strip_prefix('[') {
        let (host, after) = v6.split_once(']')?;
        match after {
            "" => (host, None),
            a => (host, Some(a.strip_prefix(':')?)),
        }
    } else {
        match rest.split_once(':') {
            Some((h, p)) => (h, Some(p)),
            None => (rest, None),
        }
    };
    if host.is_empty() {
        return None;
    }
    let port = match port {
        Some(p) => p.parse().ok()?,
        None => 3478,
    };
    Some((host.to_string(), port))
}

#[cfg(test)]
mod tests {
    use super::*;

    const TXID: [u8; 12] = [
        0xb7, 0xe7, 0xa7, 0x01, 0xbc, 0x34, 0xd6, 0x86, 0xfa, 0x87, 0xdf, 0xae,
    ];

    /// RFC 5769 §2.2 sample IPv4 response.
    const RFC_V4: [u8; 80] = [
        0x01, 0x01, 0x00, 0x3c, 0x21, 0x12, 0xa4, 0x42, 0xb7, 0xe7, 0xa7, 0x01, 0xbc, 0x34, 0xd6,
        0x86, 0xfa, 0x87, 0xdf, 0xae, // header
        0x80, 0x22, 0x00, 0x0b, 0x74, 0x65, 0x73, 0x74, 0x20, 0x76, 0x65, 0x63, 0x74, 0x6f, 0x72,
        0x20, // SOFTWARE
        0x00, 0x20, 0x00, 0x08, 0x00, 0x01, 0xa1, 0x47, 0xe1, 0x12, 0xa6, 0x43, // XOR-MAPPED
        0x00, 0x08, 0x00, 0x14, 0x2b, 0x91, 0xf5, 0x99, 0xfd, 0x9e, 0x90, 0xc3, 0x8c, 0x74, 0x89,
        0xf9, 0x2a, 0xf9, 0xba, 0x53, 0xf0, 0x6b, 0xe7, 0xd7, // MESSAGE-INTEGRITY
        0x80, 0x28, 0x00, 0x04, 0xc0, 0x7d, 0x4c, 0x96, // FINGERPRINT
    ];

    /// RFC 5769 §2.3 sample IPv6 response.
    const RFC_V6: [u8; 92] = [
        0x01, 0x01, 0x00, 0x48, 0x21, 0x12, 0xa4, 0x42, 0xb7, 0xe7, 0xa7, 0x01, 0xbc, 0x34, 0xd6,
        0x86, 0xfa, 0x87, 0xdf, 0xae, // header
        0x80, 0x22, 0x00, 0x0b, 0x74, 0x65, 0x73, 0x74, 0x20, 0x76, 0x65, 0x63, 0x74, 0x6f, 0x72,
        0x20, // SOFTWARE
        0x00, 0x20, 0x00, 0x14, 0x00, 0x02, 0xa1, 0x47, 0x01, 0x13, 0xa9, 0xfa, 0xa5, 0xd3, 0xf1,
        0x79, 0xbc, 0x25, 0xf4, 0xb5, 0xbe, 0xd2, 0xb9, 0xd9, // XOR-MAPPED
        0x00, 0x08, 0x00, 0x14, 0xa3, 0x82, 0x95, 0x4e, 0x4b, 0xe6, 0x7b, 0xf1, 0x17, 0x84, 0xc9,
        0x7c, 0x82, 0x92, 0xc2, 0x75, 0xbf, 0xe3, 0xed, 0x41, // MESSAGE-INTEGRITY
        0x80, 0x28, 0x00, 0x04, 0xc8, 0xfb, 0x0b, 0x4c, // FINGERPRINT
    ];

    #[test]
    fn rfc5769_ipv4_response() {
        assert_eq!(
            parse_binding_response(&RFC_V4, &TXID),
            Some("192.0.2.1:32853".parse().unwrap())
        );
    }

    #[test]
    fn rfc5769_ipv6_response() {
        assert_eq!(
            parse_binding_response(&RFC_V6, &TXID),
            Some(
                "[2001:db8:1234:5678:11:2233:4455:6677]:32853"
                    .parse()
                    .unwrap()
            )
        );
    }

    #[test]
    fn mapped_address_fallback() {
        let mut m = binding_request(TXID).to_vec();
        m[0..2].copy_from_slice(&[0x01, 0x01]);
        m[2..4].copy_from_slice(&[0x00, 0x0c]);
        m.extend_from_slice(&[0x00, 0x01, 0x00, 0x08, 0x00, 0x01, 0x04, 0xd2, 10, 0, 0, 1]);
        assert_eq!(
            parse_binding_response(&m, &TXID),
            Some("10.0.0.1:1234".parse().unwrap())
        );
    }

    #[test]
    fn wrong_txid_is_none() {
        let mut other = TXID;
        other[11] ^= 1;
        assert_eq!(parse_binding_response(&RFC_V4, &other), None);
    }

    #[test]
    fn non_stun_is_none() {
        assert_eq!(parse_binding_response(&[], &TXID), None);
        assert_eq!(parse_binding_response(&RFC_V4[..19], &TXID), None);
        // DTLS handshake record and an RTP header.
        let dtls = [
            0x16, 0xfe, 0xfd, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ];
        assert_eq!(parse_binding_response(&dtls, &TXID), None);
        let mut rtp = RFC_V4;
        rtp[0] = 0x80;
        assert_eq!(parse_binding_response(&rtp, &TXID), None);
        // A Binding Request, not a response.
        assert_eq!(parse_binding_response(&binding_request(TXID), &TXID), None);
    }

    #[test]
    fn truncated_never_panics() {
        for n in 0..RFC_V6.len() {
            assert_eq!(parse_binding_response(&RFC_V6[..n], &TXID), None);
        }
        // Attribute length overruns the buffer.
        let mut bogus = RFC_V4;
        bogus[38] = 0xff;
        assert_eq!(parse_binding_response(&bogus, &TXID), None);
        // Unknown family.
        let mut fam = RFC_V4;
        fam[41] = 0x03;
        assert_eq!(parse_binding_response(&fam, &TXID), None);
    }

    #[test]
    fn binding_request_layout() {
        let r = binding_request(TXID);
        assert_eq!(&r[0..2], &[0x00, 0x01]);
        assert_eq!(&r[2..4], &[0x00, 0x00]);
        assert_eq!(&r[4..8], &[0x21, 0x12, 0xa4, 0x42]);
        assert_eq!(&r[8..20], &TXID);
    }

    #[test]
    fn stun_urls() {
        let hp = |h: &str, p| Some((h.to_string(), p));
        assert_eq!(
            parse_stun_url("stun:stun.l.google.com:19302"),
            hp("stun.l.google.com", 19302)
        );
        assert_eq!(parse_stun_url("stun:example.org"), hp("example.org", 3478));
        assert_eq!(parse_stun_url("stun:[::1]:3478"), hp("::1", 3478));
        assert_eq!(parse_stun_url("stun:[::1]"), hp("::1", 3478));
        assert_eq!(
            parse_stun_url("stun:example.org:3479?transport=udp"),
            hp("example.org", 3479)
        );
        for bad in [
            "turn:example.org:3478",
            "turns:example.org",
            "stuns:example.org",
            "http://example.org",
            "stun:",
            "stun:host:notaport",
            "stun:[::1",
            "stun:[::1]x",
        ] {
            assert_eq!(parse_stun_url(bad), None, "{bad}");
        }
    }
}
