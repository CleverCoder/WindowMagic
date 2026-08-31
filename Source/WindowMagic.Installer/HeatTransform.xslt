<?xml version="1.0" encoding="utf-8"?>
<xsl:stylesheet version="1.0"
                xmlns:xsl="http://www.w3.org/1999/XSL/Transform"
                xmlns:wix="http://wixtoolset.org/schemas/v4/wxs">

  <!-- Identity transform -->
  <xsl:template match="@* | node()">
    <xsl:copy>
      <xsl:apply-templates select="@* | node()"/>
    </xsl:copy>
  </xsl:template>

  <!-- Remove components for resource assemblies that cause issues -->
  <xsl:template match="wix:Component[wix:File[contains(@Source, '.resources.dll')]]"/>

  <!-- Remove files that are known to cause harvesting issues -->
  <xsl:template match="wix:File[contains(@Source, '.resources.dll')]"/>

</xsl:stylesheet>
