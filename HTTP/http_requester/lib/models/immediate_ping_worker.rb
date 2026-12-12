class ImmediatePingWorker
  def initialize(logger, publish)
    @logger = logger
    @publish = publish
    @queue = SizedQueue.new(32)
  end

  def enqueue(message)
    return unless message["version"] == 2 && message["task"].is_a?(Hash)
    return if Time.iso8601(message.fetch("timestamp")) < Time.now.utc - 20
    @queue.push(message, true)
  rescue ThreadError
    @logger.warn("Køen til forhåndstest er fuld.")
  end

  def start!
    2.times { Thread.new { loop { perform(@queue.pop) } } }
  end

  def perform(message)
    task = message.fetch("task")
    response = CurlService.run(task, preview: true)
    @publish.call("uptime/ping/responses", response.merge(
      "type" => "ping_preview_result", "requestId" => message.fetch("requestId"),
      "path" => task["fullUrl"]
    ))
  rescue StandardError => e
    @logger.error("Forhåndstest mislykkedes (#{e.class}).")
  end
end
