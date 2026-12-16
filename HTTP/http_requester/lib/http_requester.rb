class HttpRequester
  def initialize
    @logger = Logger.new($stdout)
    @pages = PageHandler.new
    @refresh = Queue.new
    @broker = MqttBroker.new(@logger, -> { @refresh << true if @refresh.empty? })
    @jobs = Queue.new
    @icons = {}
    @icon_lock = Mutex.new
  end

  def execute
    @broker.start!
    ENV.fetch("MAX_THREADS", "5").to_i.clamp(1, 32).times do
      Thread.new { loop { measure(@jobs.pop) } }
    end
    next_sync = 0
    loop do
      now = Process.clock_gettime(Process::CLOCK_MONOTONIC)
      if now >= next_sync || !@refresh.empty?
        @refresh.clear
        next_sync = now + (sync ? 60 : 5)
      end
      @pages.due(now).each { |page| @jobs << page }
      sleep 0.25
    end
  end

  def sync
    rows = FaradayService.tasks
    @pages.synchronize(rows)
    @logger.info("Indlæste #{rows.length} aktive tjek.")
    true
  rescue StandardError => e
    @logger.warn("Måleopgaver kunne ikke opdateres (#{e.class}). Prøver igen.")
    false
  end

  def measure(page)
    return unless @pages.current?(page)
    response = CurlService.run(page.task) { @pages.current?(page) }
    return unless @pages.current?(page)
    @broker.enqueue_publish("uptime/measurements", page.measurement(response))
    fetch_icon(page.task) if page.task["needsIcon"] && response["succeeded"]
  rescue StandardError => e
    @logger.error("Måling #{page.id} mislykkedes (#{e.class}).")
  ensure
    @pages.complete(page)
  end

  private

  def fetch_icon(task)
    id = task.fetch("monitorId")
    @icon_lock.synchronize do
      return if @icons[id] && @icons[id] > Time.now
      @icons[id] = Time.now + 3600
    end
    data = CurlService.new(task).favicon
    return unless data
    @broker.enqueue_publish("uptime/update_favicon", {
      monitor_id: id, path_id: task.fetch("id"), config_version: task.fetch("configVersion"),
      favicon: Base64.strict_encode64(data)
    })
  end
end
