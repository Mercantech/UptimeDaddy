require "open3"
require "openssl"
require "uri"
require "json"
require "tempfile"
require "timeout"
require "ipaddr"
require "socket"
require "time"

# All protocols share the same target policy and failure semantics. The HTTP probe
# follows redirects one hop at a time so every destination is checked and pinned.
class CurlService
  class CheckFailed < StandardError; end

  BLOCKED = %w[
    0.0.0.0/8 10.0.0.0/8 100.64.0.0/10 127.0.0.0/8 169.254.0.0/16
    172.16.0.0/12 192.0.0.0/24 192.0.2.0/24 192.88.99.0/24 192.168.0.0/16
    198.18.0.0/15 198.51.100.0/24 203.0.113.0/24 224.0.0.0/3
    ::/96 64:ff9b::/96 64:ff9b:1::/48 100::/64 2001::/32 2001:db8::/32
    2002::/16 fc00::/7 fe80::/10 fec0::/10 ff00::/8
  ].map { |network| IPAddr.new(network) }.freeze

  def initialize(task)
    @task = task
    @type = task.fetch("checkType", "http")
    @options = task.fetch("options", {})
    @url = task.fetch("fullUrl")
    @result = { "status" => "0", "succeeded" => false }
  end

  def self.run(task, preview: false)
    # Never automatically replay a POST.
    attempts = (preview || task.dig("options", "method") == "POST") ? 1 :
      ENV.fetch("HTTP_CHECK_MAX_ATTEMPTS", "3").to_i.clamp(1, 10)
    min = ENV.fetch("HTTP_CHECK_RETRY_DELAY_SEC_MIN", "5").to_i.clamp(0, 60)
    max = ENV.fetch("HTTP_CHECK_RETRY_DELAY_SEC_MAX", "10").to_i.clamp(min, 60)
    result = nil
    attempts.times do |index|
      sleep(rand(min..max)) if index.positive?
      return if block_given? && !yield
      result = new(task).perform
      break if result["succeeded"]
    end
    result
  end

  def perform
    @started = monotonic
    Timeout.timeout(12) do
      uri = parse(@url)
      case @type
      when "http", "api" then web(uri)
      when "tcp", "tls" then socket_probe(uri)
      when "dns" then dns_probe(uri)
      else fail_check("Ukendt type af tjek.")
      end
      @result["total_time"] ||= elapsed
      limit = @options["maxTimeMs"]
      if limit && @result["total_time"] > limit
        fail_check("Svaret tog #{@result['total_time']} ms. Grænsen er #{limit} ms.")
      end
      @result["succeeded"] = true
    end
    @result
  rescue CheckFailed => e
    failure(e.message)
  rescue Timeout::Error, Errno::ETIMEDOUT
    failure("Tidsgrænsen blev overskredet.")
  rescue URI::InvalidURIError, URI::InvalidComponentError
    failure("Adressen er ugyldig.")
  rescue OpenSSL::SSL::SSLError
    failure("TLS-forbindelsen eller certifikatet kunne ikke godkendes.")
  rescue SocketError
    failure("DNS-opslaget gav ingen adresse.")
  rescue Errno::ECONNREFUSED
    failure("Forbindelsen blev afvist på den valgte port.")
  rescue SystemCallError, IOError
    failure("Kunne ikke oprette forbindelse.")
  end

  def favicon
    @started = monotonic
    uri = parse(@url)
    uri.path = "/favicon.ico"
    uri.query = nil
    Timeout.timeout(6) do
      meta, body = request(uri, "GET", 131_072)
      return body if meta["http_code"] == 200 &&
        body.start_with?("\x00\x00\x01\x00".b, "\x89PNG".b, "\xff\xd8".b, "GIF8".b)
    end
    nil
  rescue StandardError
    nil
  end

  private

  def failure(reason)
    @result["error_reason"] = reason
    @result["total_time"] ||= elapsed
    @result
  end

  def fail_check(message)
    raise CheckFailed, message
  end

  def monotonic
    Process.clock_gettime(Process::CLOCK_MONOTONIC)
  end

  def elapsed
    ((monotonic - @started) * 1000).round(2)
  end

  def parse(raw)
    uri = URI.parse(raw)
    fail_check("Kun HTTP og HTTPS uden login er tilladt.") unless
      uri.is_a?(URI::HTTP) && uri.hostname && !uri.userinfo && !uri.hostname.include?("%")
    uri
  end

  def addresses(host)
    values = Addrinfo.getaddrinfo(host, nil, nil, :STREAM).map(&:ip_address).uniq
    fail_check("DNS-opslaget gav ingen adresse.") if values.empty?
    @result["dns_lookup"] = elapsed
    # Prefer IPv4 where IPv6 connectivity is absent in Docker.
    values.sort_by { |value| value.include?(":") ? 1 : 0 }
  end

  def resolve(host)
    ips = addresses(host)
    allowed = ENV.fetch("HTTP_ALLOWED_HOSTS", "").downcase.split(",").map(&:strip)
    if @task["publicOnly"] || !allowed.include?(host.downcase)
      ips.each do |value|
        address = IPAddr.new(value).native
        if BLOCKED.any? { |network| network.include?(address) } ||
           (@task["publicOnly"] && address.ipv6? && (!IPAddr.new("2000::/3").include?(address) ||
             IPAddr.new("2001::/23").include?(address) || IPAddr.new("3fff::/20").include?(address)))
          fail_check("Adressen tilhører et internt eller reserveret netværk.")
        end
      end
    end
    ips.first
  end

  def dns_probe(uri)
    ips = addresses(uri.hostname)
    expected = @options["dnsExpected"]
    @result["observation"] = ips.first(8).join(", ")
    if expected && !expected.strip.empty? && !ips.include?(IPAddr.new(expected).to_s)
      fail_check("Forventede #{expected}. DNS svarede #{@result['observation']}.")
    end
  end

  def socket_probe(uri)
    host = uri.hostname
    port = @options["port"] || uri.port
    address = resolve(host)
    Socket.tcp(address, port, connect_timeout: 5) do |socket|
      @result["connect_to_page"] = elapsed
      @result["observation"] = "Forbindelse til port #{port} oprettet."
      next unless @type == "tls"
      context = OpenSSL::SSL::SSLContext.new
      context.set_params
      ssl = OpenSSL::SSL::SSLSocket.new(socket, context)
      begin
        ssl.hostname = host
        ssl.connect
        ssl.post_connection_check(host)
        @result["tls_hand_shake"] = elapsed
        certificate(ssl.peer_cert)
        @result["observation"] = "Gyldigt certifikat til #{@result['ssl_expires_at']}."
      ensure
        ssl.close
      end
    end
  end

  def certificate(cert)
    @result["ssl_expires_at"] ||= cert.not_after.utc.iso8601
  end

  def request(uri, method, max_body)
    ip = resolve(uri.hostname)
    # Each argument is independent, including the URL. No shell or proxy.
    args = ["curl", "-q", "--globoff", "--silent", "--noproxy", "*", "--proto", @task["publicOnly"] ? "=https" : "=https,http",
            "--connect-timeout", "5", "--max-time", "10", "--write-out", "%{json}"]
    if uri.hostname != ip
      pinned = ip.include?(":") ? "[#{ip}]" : ip
      args.push("--resolve", "#{uri.hostname}:#{uri.port}:#{pinned}")
    end
    case method
    when "HEAD" then args << "--head"
    when "OPTIONS", "POST" then args.push("--request", method)
    when "GET" then nil
    else fail_check("Metoden er ikke understøttet.")
    end
    Tempfile.create("uptimedaddy") do |tmp|
      args.push("--max-filesize", max_body.to_s) if max_body
      args.push("--output", max_body ? tmp.path : File::NULL, "--url", uri.to_s)
      stdout, _, status = Open3.capture3(*args)
      unless status.success?
        fail_check({
          6 => "DNS-opslaget mislykkedes.", 7 => "Forbindelsen blev afvist.",
          28 => "Tidsgrænsen blev overskredet.", 35 => "TLS-forbindelsen mislykkedes.",
          60 => "Certifikatet kunne ikke godkendes.", 63 => "Svarindholdet er for stort til validering."
        }.fetch(status.exitstatus, "HTTP-kaldet mislykkedes."))
      end
      meta = JSON.parse(stdout)
      [meta, max_body ? File.binread(tmp.path, max_body) : nil]
    end
  end

  def web(uri)
    method = @options.fetch("method", "GET")
    require_body = @type == "api" || !@task["keyword"].to_s.empty?
    6.times do |step|
      meta, body = request(uri, method, require_body ? 1_048_576 : nil)
      cert = meta["certs"].to_s[/-----BEGIN CERTIFICATE-----.*?-----END CERTIFICATE-----/m]
      certificate(OpenSSL::X509::Certificate.new(cert)) if cert && step.zero?
      code = meta.fetch("http_code")
      @result["status"] = code.to_s
      if @options.fetch("followRedirects", true) && [301, 302, 303, 307, 308].include?(code) &&
         !meta["redirect_url"].to_s.empty?
        uri = parse(meta["redirect_url"])
        method = "GET" if method == "POST" && [301, 302, 303].include?(code)
        next
      end
      offset = elapsed - meta.fetch("time_total") * 1000
      { "connect_to_page" => "time_connect", "tls_hand_shake" => "time_appconnect",
        "time_to_first_byte" => "time_starttransfer" }.each do |target, source|
        @result[target] = meta[source].to_f.zero? ? 0 : (offset + meta[source] * 1000).round(2)
      end
      @result["total_time"] = elapsed
      codes = @options.fetch("statusCodes", "200-299")
      valid = codes.split(",").any? do |item|
        first, last = item.strip.split("-").map(&:to_i)
        code.between?(first, last || first)
      end
      fail_check("Forventede HTTP #{codes}. Modtog HTTP #{code}.") unless valid
      @result["observation"] = "HTTP #{code}"
      keyword = @task["keyword"].to_s
      unless keyword.empty?
        required = @task.fetch("keywordMustContain", true)
        @result["keyword_matched"] = body.include?(keyword.b) == required
        fail_check(required ? "Den krævede tekst mangler." : "Svaret indeholder den forbudte tekst.") unless @result["keyword_matched"]
      end
      validate_json(body) if @type == "api"
      return
    end
    fail_check("For mange omdirigeringer.")
  end

  def validate_json(body)
    value = JSON.parse(body)
    field = @options["jsonField"].to_s
    return if field.empty?
    field.split(".").each do |part|
      value = if value.is_a?(Hash) && value.key?(part)
                value[part]
              elsif value.is_a?(Array) && part.match?(/\A\d+\z/) && part.to_i < value.size
                value[part.to_i]
              else
                fail_check("JSON-feltet #{field} mangler.")
              end
    end
    expected = @options["jsonExpected"]
    return if expected.nil? || expected.empty?
    begin
      parsed = JSON.parse(expected)
    rescue JSON::ParserError
      parsed = expected
    end
    return if value == parsed
    observed = value.is_a?(Hash) || value.is_a?(Array) ? "sammensat værdi" : JSON.generate(value)[0, 80]
    fail_check("JSON-feltet #{field} skulle være #{expected[0, 80]}, men var #{observed}.")
  rescue JSON::ParserError
    fail_check("Svaret er ikke gyldig JSON.")
  end
end
