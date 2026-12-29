# Sends one command to a running Debug Molo and prints its answer:
#   state | open <host name> | key <Ctrl+Shift+D> | type <text, \r for Enter> | screen | js <script>
param([Parameter(ValueFromRemainingArguments)][string[]]$command)
$pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'molo-dev', [System.IO.Pipes.PipeDirection]::InOut)
$pipe.Connect(5000)
$writer = New-Object System.IO.StreamWriter($pipe, (New-Object System.Text.UTF8Encoding($false)))
$writer.NewLine = "`n"
$writer.WriteLine(($command -join ' '))
$writer.Flush()
$reader = New-Object System.IO.StreamReader($pipe, [System.Text.Encoding]::UTF8)
$reader.ReadLine()
$pipe.Dispose()
