require "spec_helper"
require_relative "../../lib/boot_loader"
require "tmpdir"

RSpec.describe MqttBroker do
  let(:sample) { { version: 2, pages: [{ sample_id: SecureRandom.uuid, id: 7 }] } }
  let(:client) { instance_double(MQTT::Client) }
  let(:topic) { "uptime/measurements" }

  def worker
    described_class.new(Logger.new(nil), -> {})
  end

  around do |example|
    Dir.mktmpdir do |dir|
      @dir = dir
      previous = ENV["MEASUREMENT_SPOOL"]
      ENV["MEASUREMENT_SPOOL"] = dir
      example.run
    ensure
      ENV["MEASUREMENT_SPOOL"] = previous
    end
  end

  it "bevarer sample_id efter manglende PUBACK og genstart" do
    first = worker
    first.enqueue_publish(topic, sample)
    expect(client).to receive(:publish).with(topic, sample.to_json, false, 1).twice.and_return(-1, 200)
    expect { first.send(:publish_next, client) }.to raise_error(MQTT::ProtocolException)
    expect(Dir.children(@dir).size).to eq(1)
    worker.send(:publish_next, client)
    expect(Dir.children(@dir)).to be_empty
  end

  it "afsender de ældste målinger først og prøver samme måling igen efter afbrydelse" do
    sender = worker
    sender.enqueue_publish(topic, sample)
    next_sample = { version: 2, pages: [{ sample_id: SecureRandom.uuid, id: 8 }] }
    sender.enqueue_publish(topic, next_sample)
    restarted = worker
    expect(client).to receive(:publish).with(topic, sample.to_json, false, 1).ordered.and_raise(IOError)
    expect(client).to receive(:publish).with(topic, sample.to_json, false, 1).ordered.and_return(100)
    expect(client).to receive(:publish).with(topic, next_sample.to_json, false, 1).ordered.and_return(100)
    expect { restarted.send(:publish_next, client) }.to raise_error(IOError)
    2.times { restarted.send(:publish_next, client) }
    expect(Dir.children(@dir)).to be_empty
  end

  it "gemmer aldrig testresultater eller favicons på disk" do
    sender = worker
    sender.enqueue_publish("uptime/ping/responses", sample)
    sender.enqueue_publish("uptime/update_favicon", sample)
    expect(Dir.children(@dir)).to be_empty
  end
end
