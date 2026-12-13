import { useLayoutEffect } from "react";
import { useLocation } from "react-router-dom";
import CreditsBanner from "../../components/CreditsBanner";
import { PLATFORM_PARTS, REPORT_HIGHLIGHTS, REPORT_META } from "../../util/credits";
import PlatformParts from "./PlatformParts";
import "./style.css";

export default function DevelopersPage() {
  const { hash } = useLocation();
  useLayoutEffect(() => {
    const link = hash.startsWith("#profil-") && document.getElementById(hash.slice(1));
    if (link) {
      link.focus({ preventScroll:true });
      link.closest("li").scrollIntoView({ block:"nearest" });
    }
  }, [hash]);

  return <div className="developers-page">
    <CreditsBanner/>
    <section className="developers-origin">
      <h2>Fra projektrapporten</h2>
      <p>Det begyndte som et projekt på {REPORT_META.school}. Målet var at vise, om en hjemmeside svarede, og hvor lang tid besøget tog.</p>
      <p>{new Intl.ListFormat("da").format(REPORT_META.originalAuthors)} afleverede <cite>{REPORT_META.title}</cite> den {REPORT_META.delivered}.</p>
      <div className="developers-highlights">
        {REPORT_HIGHLIGHTS.map(item => <section key={item.title}>
          <h3>{item.title}</h3>
          <p>{item.text}</p>
        </section>)}
      </div>
    </section>
    <PlatformParts parts={PLATFORM_PARTS}/>
  </div>;
}
