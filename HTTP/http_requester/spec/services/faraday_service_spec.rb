require "spec_helper"
require_relative "../../lib/services/faraday_service"

RSpec.describe FaradayService do
  let(:key) { "a" * 32 }
  before do
    allow(ENV).to receive(:fetch).and_call_original
    allow(ENV).to receive(:fetch).with("WORKER_KEY", "").and_return(key)
  end

  it "henter opgaver med separat nøgle uden login" do
    stub_request(:get, "http://uptimedaddy-api:8080/api/Monitors")
      .with(headers: { "X-Worker-Key" => key }).to_return(status: 200, body: '[{"id":11}]')
    expect(described_class.tasks).to eq([{ "id" => 11 }])
  end

  it "følger aldrig redirects med en tjenestenøgle" do
    stub_request(:get, "http://uptimedaddy-api:8080/api/Monitors")
      .to_return(status: 302, headers: { "Location" => "https://example.test/" })
    expect { described_class.tasks }.to raise_error(/302/)
  end

  it "læser en delt nøglefil når miljøvariablen er tom" do
    require "tempfile"
    Tempfile.create("worker-key") do |file|
      file.puts(key)
      file.flush
      allow(ENV).to receive(:fetch).with("WORKER_KEY", "").and_return(" ")
      allow(ENV).to receive(:[]).and_call_original
      allow(ENV).to receive(:[]).with("WORKER_KEY_FILE").and_return(file.path)
      stub_request(:get, "http://uptimedaddy-api:8080/api/Monitors")
        .with(headers: { "X-Worker-Key" => key }).to_return(status: 200, body: "[]")
      expect(described_class.tasks).to eq([])
    end
  end

  it "sender intet kald uden gyldig nøgle" do
    allow(ENV).to receive(:fetch).with("WORKER_KEY", "").and_return("kort")
    expect { described_class.tasks }.to raise_error(ArgumentError)
  end
end
