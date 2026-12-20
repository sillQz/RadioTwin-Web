#!/usr/bin/env python3
"""Local HTTP-to-SCPI bridge for RadioTwin Web. Uses only Python stdlib."""

import argparse
import json
import socket
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


def query(reader, writer, command):
    if not command:
        return ""
    writer.write((command.strip() + "\n").encode("ascii"))
    writer.flush()
    answer = reader.readline()
    if not answer:
        raise OSError(f"SCPI instrument closed connection after {command}")
    return answer.decode("ascii", errors="replace").strip()


def as_float(value, name):
    try:
        return float(value.replace(",", "."))
    except (TypeError, ValueError) as error:
        raise ValueError(f"SCPI response for {name} is not a number: {value!r}") from error


def handler_factory(config):
    class Handler(BaseHTTPRequestHandler):
        def end_headers(self):
            self.send_header("Access-Control-Allow-Origin", config.origin)
            self.send_header("Access-Control-Allow-Headers", "content-type")
            self.send_header("Access-Control-Allow-Methods", "POST, OPTIONS")
            super().end_headers()

        def do_OPTIONS(self):
            self.send_response(204)
            self.end_headers()

        def do_POST(self):
            if self.path.rstrip("/") != "/api/measure":
                self.send_error(404)
                return
            try:
                length = int(self.headers.get("Content-Length", "0"))
                request = json.loads(self.rfile.read(length) or b"{}")
                commands = request.get("queries") or {}
                with socket.create_connection((config.instrument_host, config.instrument_port), config.timeout) as connection:
                    connection.settimeout(config.timeout)
                    reader = connection.makefile("rb")
                    writer = connection.makefile("wb")
                    identity = query(reader, writer, commands.get("idn", "*IDN?"))
                    result = {
                        "timestamp": datetime.now(timezone.utc).isoformat(),
                        "source": f"SCPI {identity or config.instrument_host}",
                        "scenarioKey": request.get("scenario") or "baseline",
                        "severity": max(0.0, min(100.0, float(request.get("severity", 0)))),
                        "signalDbm": as_float(query(reader, writer, commands.get("signal", "MEAS:SIGNAL_DBM?")), "signal"),
                        "snrDb": as_float(query(reader, writer, commands.get("snr", "MEAS:SNR_DB?")), "snr"),
                        "ber": max(0.0, as_float(query(reader, writer, commands.get("ber", "MEAS:BER?")), "ber")),
                        "temperatureC": as_float(query(reader, writer, commands.get("temperature", "MEAS:TEMP_C?")), "temperature"),
                        "powerFactor": as_float(query(reader, writer, commands.get("powerFactor", "MEAS:POWER_FACTOR?")), "powerFactor"),
                    }
                self.reply(200, result)
            except Exception as error:  # Report instrument/protocol details to the local UI.
                self.reply(502, {"error": str(error), "type": type(error).__name__})

        def reply(self, status, payload):
            body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, format_, *args):
            print(f"[{self.log_date_time_string()}] {format_ % args}")

    return Handler


def main():
    parser = argparse.ArgumentParser(description="RadioTwin local HTTP-to-SCPI bench gateway")
    parser.add_argument("--instrument-host", default="127.0.0.1")
    parser.add_argument("--instrument-port", type=int, default=5025)
    parser.add_argument("--listen-host", default="127.0.0.1")
    parser.add_argument("--listen-port", type=int, default=5088)
    parser.add_argument("--timeout", type=float, default=5.0)
    parser.add_argument("--origin", default="*")
    args = parser.parse_args()
    server = ThreadingHTTPServer((args.listen_host, args.listen_port), handler_factory(args))
    print(f"RadioTwin Bench Gateway: http://{args.listen_host}:{args.listen_port}/api/measure")
    print(f"SCPI instrument: {args.instrument_host}:{args.instrument_port}")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()


if __name__ == "__main__":
    main()
