require "spec_helper"
require_relative "../../lib/services/curl_service"

RSpec.describe CurlService do
  let(:task) { { "checkType" => "http", "fullUrl" => "https://example.test/", "options" => {} } }
  let(:meta) { { "http_code" => 200, "time_total" => 0.001 } }
  def run_check(item = task)
    described_class.run(item, preview: true)
  end

  it "bevarer HTTP 200 uanset resultatet af de enkelte tekst- og JSON-krav" do
    allow_any_instance_of(CurlService).to receive(:request).and_return([meta, '{"status":"healthy"}'])
    expect(run_check["succeeded"]).to be true
    expect(run_check(task.merge("keyword" => "Log ind"))).to include("status" => "200", "succeeded" => false)
    expect(run_check(task.merge("keyword" => "Log ind", "keywordMustContain" => false))["succeeded"]).to be true
    api = task.merge("checkType" => "api", "options" => { "jsonField" => "status", "jsonExpected" => "healthy" })
    expect(run_check(api)["succeeded"]).to be true
    api["options"]["jsonExpected"] = "unhealthy"
    expect(run_check(api)["error_reason"]).to include("healthy", "unhealthy")
  end

  it "validerer indlejrede JSON-felter, lister, typer og ugyldigt JSON" do
    api = task.merge("checkType" => "api", "options" => { "jsonField" => "checks.0.ok", "jsonExpected" => "true" })
    allow_any_instance_of(CurlService).to receive(:request).and_return(
      [meta, '{"checks":[{"ok":true}]}'], [meta, '{"checks":[{"ok":"true"}]}'], [meta, '{}'], [meta, 'x'])
    probe = described_class.new(api)
    expect(probe.perform["succeeded"]).to be true
    expect(probe.perform["error_reason"]).to include("true")
    expect(probe.perform["error_reason"]).to include("mangler")
    expect(probe.perform["error_reason"]).to include("gyldig JSON")
  end

  it "anvender egne statuskoder, redirects og svartidsgrænse" do
    allow_any_instance_of(CurlService).to receive(:request).and_return(
      [meta.merge("http_code" => 301, "redirect_url" => "https://example.test/next"), ""])
    expect(run_check["error_reason"]).to include("omdirigeringer")
    task["options"].merge!("followRedirects" => false, "statusCodes" => "200-299,301")
    expect(run_check["succeeded"]).to be true
    task["options"]["maxTimeMs"] = 100
    allow_any_instance_of(CurlService).to receive(:elapsed).and_return(250)
    expect(run_check["error_reason"]).to include("250 ms", "100 ms")
  end

  it "genforsøger GET og stopper ved første succes" do
    allow(ENV).to receive(:fetch).and_call_original
    allow(ENV).to receive(:fetch).with("HTTP_CHECK_MAX_ATTEMPTS", "3").and_return("3")
    allow(described_class).to receive(:sleep)
    probe = instance_double(described_class)
    allow(described_class).to receive(:new).and_return(probe)
    expect(probe).to receive(:perform).twice.and_return({ "succeeded" => false }, { "succeeded" => true })
    expect(described_class.run(task)["succeeded"]).to be true
  end

  it "sammenligner forventet DNS-adresse" do
    allow_any_instance_of(CurlService).to receive(:addresses).and_return(["192.0.2.1"])
    expect(run_check(task.merge("checkType" => "dns", "options" => { "dnsExpected" => "192.0.2.5" }))["error_reason"])
      .to include("192.0.2.1", "192.0.2.5")
  end

  it "afviser interne mål som standard og undersøger også omdirigeringer" do
    allow_any_instance_of(CurlService).to receive(:addresses).and_return(["127.0.0.1"])
    expect(run_check["error_reason"]).to include("internt")
    expect(run_check(task.merge("checkType" => "tcp"))["error_reason"]).to include("internt")
    expect(run_check(task.merge("checkType" => "tls"))["error_reason"]).to include("internt")
  end

  it "registrerer lukket TCP-port" do
    allow_any_instance_of(CurlService).to receive(:resolve).and_return("127.0.0.1")
    allow(Socket).to receive(:tcp).and_raise(Errno::ECONNREFUSED)
    expect(run_check(task.merge("checkType" => "tcp"))["error_reason"]).to include("afvist")
  end

  it "holder LUP-tjek på offentlige adresser selv med lokale testundtagelser" do
    allow(ENV).to receive(:fetch).and_call_original
    allow(ENV).to receive(:fetch).with("HTTP_ALLOWED_HOSTS", "").and_return("example.test")
    probe = described_class.new(task.merge("publicOnly" => true))
    allow(probe).to receive(:addresses).and_return(["8.8.8.8", "::ffff:127.0.0.1"])
    expect(Open3).not_to receive(:capture3)
    expect(probe.perform["error_reason"]).to include("internt")
  end

  it "afbryder genforsøg hvis jobbet er taget ud af måleplanen" do
    allow(described_class).to receive(:sleep)
    allow(ENV).to receive(:fetch).and_call_original
    allow(ENV).to receive(:fetch).with("HTTP_CHECK_MAX_ATTEMPTS", "3").and_return("3")
    probe = instance_double(described_class)
    allow(described_class).to receive(:new).and_return(probe)
    expect(probe).to receive(:perform).once.and_return({ "succeeded" => false })
    count = 0
    expect(described_class.run(task) { (count += 1) == 1 }).to be_nil
  end

  it "bevarer selvstændige udløbsdatoer ved samtidige HTTPS-tjek" do
    key = OpenSSL::PKey::RSA.new(2048)
    dates = [3, 45].map { |days| Time.now.utc + days * 86400 }
    results = dates.map do |date|
      certificate = OpenSSL::X509::Certificate.new
      certificate.subject = certificate.issuer = OpenSSL::X509::Name.parse("/CN=example.test")
      certificate.public_key = key.public_key
      certificate.not_before = Time.now.utc - 3600
      certificate.not_after = date
      certificate.sign(key, OpenSSL::Digest.new("SHA256"))
      probe = described_class.new(task)
      allow(probe).to receive(:request).and_return([meta.merge("certs" => certificate.to_pem), ""])
      probe.perform.fetch("ssl_expires_at")
    end
    expect(results).to eq(dates.map(&:iso8601))
  end

  it "tillader ikke omdirigering fra en offentlig side til et privat mål" do
    probe = described_class.new(task)
    allow(probe).to receive(:addresses).and_return(["8.8.8.8"], ["127.0.0.1"])
    response = meta.merge("http_code" => 302, "redirect_url" => "http://127.0.0.1/")
    expect(Open3).to receive(:capture3).once.and_return([response.to_json, "", double(success?: true)])
    expect(probe.perform["error_reason"]).to include("internt")
  end

  it "genforsøger aldrig et POST-kald" do
    probe = instance_double(described_class)
    allow(described_class).to receive(:new).and_return(probe)
    expect(probe).to receive(:perform).once.and_return({ "succeeded" => false })
    expect(described_class.run(task.merge("options" => { "method" => "POST" }))["succeeded"]).to be false
  end

  it "måler HTTP på en lokal testserver uden eksterne kald" do
    server = TCPServer.new("127.0.0.1", 0)
    allow(ENV).to receive(:fetch).and_call_original
    allow(ENV).to receive(:fetch).with("HTTP_ALLOWED_HOSTS", "").and_return("127.0.0.1")
    responder = Thread.new do
      client = server.accept
      client.gets until $_ == "\r\n"
      client.write("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK")
      client.close
    end
    actual = run_check(task.merge("fullUrl" => "http://127.0.0.1:#{server.addr[1]}/", "keyword" => "OK"))
    expect(actual).to include("status" => "200", "succeeded" => true, "keyword_matched" => true)
    expect(actual["total_time"]).to be_positive
  ensure
    responder&.kill
    server&.close
  end
end
