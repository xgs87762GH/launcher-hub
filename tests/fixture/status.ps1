# Demo target: exit 0 when the fake service is listening on 18099.
$port = 18099
try {
    $c = New-Object Net.Sockets.TcpClient
    $c.Connect('127.0.0.1', $port)
    $c.Close()
    Write-Output "running"
    exit 0
} catch {
    Write-Output "stopped"
    exit 1
}
