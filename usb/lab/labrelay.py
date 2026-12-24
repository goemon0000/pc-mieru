"""labrelay.py <listen address> <listen port> <to address> <to port>   A plain TCP relay, to reach the PC under test through the main PC."""
import socket
import sys
import threading


def pump(source, target):
    try:
        while data := source.recv(65536):
            target.sendall(data)
    except OSError:
        pass
    for end in (source, target):
        try:
            end.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass


def serve(client, address):
    with client:
        try:
            target = socket.create_connection(address, 10)
        except OSError as error:
            print("no connection:", error, flush=True)
            return
        with target:
            target.settimeout(None)
            back = threading.Thread(target=pump, args=(client, target), daemon=True)
            back.start()
            pump(target, client)
            back.join()


def main():
    address = (sys.argv[3], int(sys.argv[4]))
    with socket.create_server((sys.argv[1], int(sys.argv[2]))) as server:
        while True:
            client, _ = server.accept()
            threading.Thread(target=serve, args=(client, address), daemon=True).start()


if __name__ == "__main__":
    main()
