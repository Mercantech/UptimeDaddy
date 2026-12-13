import { useState } from "react";
import { ArrowLeft, ArrowRight, BookOpen, GraduationCap, Rocket, Users } from "lucide-react";
import { REPORT_META } from "../../util/credits";
import "./story.css";

const chapters = [
  {
    icon: GraduationCap,
    label: REPORT_META.school,
    title: "Tre elever og en Raspberry Pi",
    text: `${new Intl.ListFormat("da").format(REPORT_META.originalAuthors)} ville vide, om en hjemmeside svarede, og hvad der tog tid. En lille Raspberry Pi besøgte siderne. På skærmen blev svartiderne til grafer.`,
    source: `${REPORT_META.title} · afleveret ${REPORT_META.delivered}`,
  },
  {
    icon: Users,
    label: "Fra projektrapporten",
    title: "100 brugere, ét tjek",
    text: "Hvad hvis 100 brugere fulgte den samme hjemmeside? Holdets løsning var at samle de ens forespørgsler. Pi’en besøgte kun adressen én gang i hver runde, og alle 100 brugere fik glæde af resultatet.",
    source: "Regneeksempel fra projektrapporten, side 42.",
  },
  {
    icon: Rocket,
    label: "UptimeDaddy 2.0",
    title: "Hvem tager vagten?",
    text: "Efter H5 byggede Mathias videre på projektet. I dag kan et hold dele monitorer, aftale, hvem der tager vagten, og følge et nedbrud fra den første alarm til den sidste opdatering på statussiden.",
    source: "Videreudvikling efter H5",
  },
];

export default function ProjectStory() {
  const [chapter, setChapter] = useState(0);
  const { icon:Icon, label, title, text, source } = chapters[chapter];
  function move(delta) {
    setChapter(previous => (previous + delta + chapters.length) % chapters.length);
  }

  return <section className="project-story dev-section" aria-labelledby="story-title">
    <div className="dev-heading">
      <h2 id="story-title">Historien om UptimeDaddy</h2>
      <div className="story-pager">
        <button type="button" onClick={() => move(-1)} aria-label="Forrige kapitel"><ArrowLeft/></button>
        <span aria-label={`Kapitel ${chapter + 1} af ${chapters.length}`}>{chapter + 1} / {chapters.length}</span>
        <button type="button" onClick={() => move(1)} aria-label="Næste kapitel"><ArrowRight/></button>
      </div>
    </div>
    <div className="story-spread" aria-live="polite" aria-atomic="true">
      <div className="story-scene" data-scene={chapter} aria-hidden="true"/>
      <div className="story-copy">
        <span className="dev-kicker"><Icon aria-hidden="true"/>{label}</span>
        <h3>{title}</h3>
        <p>{text}</p>
        <small>{chapter < 2 && <BookOpen aria-hidden="true"/>}{source}</small>
      </div>
    </div>
  </section>;
}
