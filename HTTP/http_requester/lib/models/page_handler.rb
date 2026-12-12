# Keep schedule and in-flight work for unchanged tasks during a refresh.
class PageHandler
  def initialize
    @pages = {}
    @mutex = Mutex.new
  end

  def synchronize(rows)
    @mutex.synchronize do
      @pages = rows.to_h do |row|
        id = row.fetch("id")
        old = @pages[id]
        [id, old&.same_job?(row) ? old : Page.new(row)]
      end
    end
  end

  def due(now)
    @mutex.synchronize do
      @pages.values.select do |page|
        next false if page.running || page.next_check > now
        page.next_check = now + page.interval_time
        page.running = true
      end
    end
  end

  def current?(page)
    @mutex.synchronize { @pages[page.id].equal?(page) }
  end

  def complete(page)
    @mutex.synchronize { page.running = false }
  end
end
