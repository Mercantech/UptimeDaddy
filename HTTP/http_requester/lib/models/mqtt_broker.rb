require "mqtt"
require "json"
require "fileutils"
require "securerandom"

class MqttBroker
  MEASUREMENTS = "uptime/measurements".freeze

  def initialize(logger, refresh)
    @logger = logger
    @refresh = refresh
    @publish_queue = SizedQueue.new(5000)
    @spool = ENV["MEASUREMENT_SPOOL"].to_s.strip
    @recovered = []
    unless @spool.empty?
      FileUtils.mkdir_p(@spool, mode: 0o700)
      # Replay oldest first without filling the bounded producer queue at startup.
      @recovered = Dir.glob(File.join(@spool, "sample-*.json")).sort.reverse
      @logger.info("Genindlæser #{@recovered.size} uafsendte målinger.") unless @recovered.empty?
    end
    @preview = ImmediatePingWorker.new(logger, method(:enqueue_publish))
    @settings = { host: ENV.fetch("MQTT_HOST", "mqtt"), port: ENV.fetch("MQTT_PORT", 1883).to_i, keep_alive: 20 }
    if ENV["MQTT_USER"]
      @settings.merge!(username: ENV["MQTT_USER"], password: ENV["MQTT_PASSWORD"])
    end
  end

  def start!
    @preview.start!
    with_connection do |client|
      client.subscribe("uptime/monitors/+" => 1, "uptime/ping/requests" => 1)
      @refresh.call
      client.get { |topic, payload| receive(topic, payload) }
    end
    with_connection { |client| loop { publish_next(client) } }
  end

  def enqueue_publish(topic, payload)
    data = JSON.generate(payload)
    file = persist(data) if topic == MEASUREMENTS && !@spool.empty?
    @publish_queue << [topic, data, file]
  end

  def receive(topic, payload)
    if topic == "uptime/ping/requests"
      @preview.enqueue(JSON.parse(payload))
    else
      @refresh.call
    end
  rescue StandardError => e
    @logger.warn("Ugyldig MQTT-besked (#{e.class}).")
  end

  private

  def persist(data)
    name = "sample-#{Time.now.utc.strftime('%Y%m%d%H%M%S%N')}-#{SecureRandom.uuid}"
    temp = File.join(@spool, "#{name}.tmp")
    file = File.join(@spool, "#{name}.json")
    File.open(temp, "wx", 0o600) do |out|
      out.write(data)
      out.fsync
    end
    File.rename(temp, file)
    file
  rescue SystemCallError => e
    @logger.error("Måling kan kun gemmes i hukommelsen (#{e.class}).")
    nil
  ensure
    FileUtils.rm_f(temp) if temp
  end

  # Only the publisher thread touches @pending. mqtt 0.7 returns -1 for a
  # missing PUBACK. Keep the same payload and sample_id across every retry.
  def publish_next(client)
    unless @pending
      file = @recovered.last
      if file
        @pending = [MEASUREMENTS, File.binread(file), file]
        @recovered.pop
      else
        @pending = @publish_queue.pop
      end
    end
    topic, data, file = @pending
    ack = client.publish(topic, data, false, 1)
    raise MQTT::ProtocolException, "PUBACK mangler" if ack == -1
    File.delete(file) if file && File.exist?(file)
    @pending = nil
  end

  def with_connection
    Thread.new do
      loop do
        begin
          MQTT::Client.connect(@settings.dup) { |client| yield client }
        # mqtt 0.7 raises its protocol/disconnect exceptions outside StandardError.
        rescue MQTT::Exception, StandardError => e
          @logger.warn("MQTT afbrudt (#{e.class}), forsøger igen.")
        end
        sleep 2
      end
    end
  end
end
