import { useLayoutEffect } from "react";
import { useLocation } from "react-router-dom";
import CreditsBanner from "../../components/CreditsBanner";
import { PLATFORM_PARTS } from "../../util/credits";
import ProjectStory from "./ProjectStory";
import CheckDemo from "./CheckDemo";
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
    <ProjectStory/>
    <CheckDemo/>
    <PlatformParts parts={PLATFORM_PARTS}/>
  </div>;
}
