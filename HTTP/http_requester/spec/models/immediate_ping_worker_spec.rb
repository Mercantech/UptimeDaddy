require "spec_helper"
require_relative "../../lib/boot_loader"

RSpec.describe ImmediatePingWorker do
  let(:messages) { [] }
  let(:worker) { ImmediatePingWorker.new(Logger.new(nil), ->(topic, result) { messages << [topic, result] }) }
  let(:task) { { "fullUrl" => "https://example.test", "keyword" => "Log ind" } }
  let(:message) { { "version" => 2, "requestId" => "abc", "task" => task, "timestamp" => Time.now.utc.iso8601 } }

  it "samme validering i forhåndstest uden at gemme målingen" do
    expect(CurlService).to receive(:run).with(task, preview: true).and_return({ "succeeded" => false, "status" => "200" })
    worker.perform(message)
    expect(messages.size).to eq(1)
    expect(messages.first.first).to eq("uptime/ping/responses")
    expect(messages.first.last).to include("requestId" => "abc", "succeeded" => false, "status" => "200")
  end

  it "genindlæser snapshot efter MQTT-ændringer" do
    refreshed = false
    broker = MqttBroker.new(Logger.new(nil), -> { refreshed = true })
    broker.receive("uptime/monitors/changed", "{}")
    expect(refreshed).to be true
  end

  it "prøver igen efter MQTT::ProtocolException, som ikke arver fra StandardError" do
    log = Logger.new(nil)
    broker = MqttBroker.new(log, -> {})
    allow(broker).to receive(:sleep)
    attempts = 0
    allow(MQTT::Client).to receive(:connect) do
      attempts += 1
      raise MQTT::ProtocolException, "simuleret afbrydelse" if attempts == 1
      Thread.exit
    end
    thread = broker.send(:with_connection) {}
    expect(thread.join(2)).not_to be_nil
    expect(attempts).to eq(2)
  ensure
    thread&.kill
  end
end
