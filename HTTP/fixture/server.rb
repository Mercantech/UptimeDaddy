# frozen_string_literal: true

require "socket"
require "json"
require "timeout"

STATE = "/tmp/fixture-status"

# Only docker compose exec can change the response, never a network request.
if ARGV.any?
  abort "Vælg 200 eller 503." unless %w[200 503].include?(ARGV.first)
  File.write(STATE, ARGV.first)
  puts "Fixture svarer nu med HTTP #{ARGV.first}."
  exit
end

$stdout.sync = true
server = TCPServer.new("0.0.0.0", 7000)
puts "Lokal testside lytter på port 7000."
loop do
  socket = server.accept
  begin
    Timeout.timeout(4) do
      request = socket.gets(2048)
      next unless request
      method, path = request.split
      while (line = socket.gets(8192)) && line != "\r\n"
        # Drain HTTP headers, never log or echo their contents.
      end
      sleep 0.4 if path == "/slow"
      code = File.exist?(STATE) && File.read(STATE) == "503" ? 503 : 200
      body = JSON.generate(status: code == 200 ? "healthy" : "unhealthy", method: method)
      headers = ["Content-Type: application/json", "Content-Length: #{body.bytesize}", "Connection: close"]
      if path == "/redirect"
        code = 302
        headers << "Location: /health"
      end
      phrase = { 200 => "OK", 503 => "Service Unavailable", 302 => "Found" }.fetch(code)
      socket.write("HTTP/1.1 #{code} #{phrase}\r\n#{headers.join("\r\n")}\r\n\r\n")
      socket.write(body) unless method == "HEAD"
    end
  rescue Timeout::Error, IOError, SystemCallError
    # A connection probe can close immediately without sending an HTTP request.
  ensure
    socket.close
  end
end
