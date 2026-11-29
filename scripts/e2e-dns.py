#!/usr/bin/env python3
"""Tiny DNS server for the update test.

Answers A lookups for updates.couchbox.test with 10.0.2.2, which is the QEMU
user-net address of the host. Everything else is NXDOMAIN. systemd-resolved in
the guest is pointed at this server for the couchbox.test routing domain.
"""

from __future__ import annotations

import socket
import struct
import sys


def qname_at(data: bytes, offset: int) -> tuple[str, int]:
    labels: list[str] = []
    while True:
        length = data[offset]
        if length == 0:
            return ".".join(labels), offset + 1
        if length & 0xC0:
            pointer = ((length & 0x3F) << 8) | data[offset + 1]
            rest, _ = qname_at(data, pointer)
            if rest:
                labels.append(rest)
            return ".".join(labels), offset + 2
        labels.append(data[offset + 1 : offset + 1 + length].decode())
        offset += 1 + length


def main() -> None:
    port = int(sys.argv[1])
    address = socket.inet_aton("10.0.2.2")
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.bind(("0.0.0.0", port))
    while True:
        data, peer = sock.recvfrom(512)
        if len(data) < 12:
            continue
        name, offset = qname_at(data, 12)
        qtype = data[offset : offset + 2]
        question = data[12 : offset + 4]
        if name == "updates.couchbox.test" and qtype == b"\x00\x01":
            header = data[:2] + b"\x81\x80" + b"\x00\x01\x00\x01\x00\x00\x00\x00"
            answer = b"\xc0\x0c" + b"\x00\x01\x00\x01" + struct.pack(">IH", 60, 4) + address
            sock.sendto(header + question + answer, peer)
        else:
            header = data[:2] + b"\x81\x83" + data[4:6] + b"\x00\x00\x00\x00\x00\x00"
            sock.sendto(header + question, peer)


if __name__ == "__main__":
    main()
