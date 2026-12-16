function chart(id,x0,x1,y0,y1,series){
  const wide=id==="arc",w=wide?1050:500,h=wide?226:270;
  const X=x=>52+(w-77)*(x-x0)/(x1-x0),Y=y=>h-31-(h-50)*(y-y0)/(y1-y0);
  let html="";
  for(let j=0;j<=4;j++){
    const x=x0+(x1-x0)*j/4,y=y0+(y1-y0)*j/4;
    html+='<path stroke="#e0e7e7" d="M52 '+Y(y)+'H'+(w-25)+' M'+X(x)+' 19V'+(h-31)+'"/>';
    html+='<text text-anchor="end" x="43" y="'+(Y(y)+4)+'">'+y.toFixed(wide?1:2)+'</text>';
    html+='<text text-anchor="middle" x="'+X(x)+'" y="'+(h-9)+'">'+(wide?x+"°":x.toFixed(id==="profile"?1:2))+'</text>';
  }
  for(const [k,points] of series){
    html+='<polyline fill="none" stroke="'+colors[k]+'" stroke-width="'+[2.5,2.1,1.8,2,1.4][k]+'" '+(k===2?'stroke-dasharray="6 4"':'')+' points="'+points.map(([x,y])=>X(x)+","+Y(y)).join(" ")+'"/>';
    if(!wide&&k===0) for(const [x,y] of [points[0],points.at(-1)])html+='<circle cx="'+X(x)+'" cy="'+Y(y)+'" r="3" fill="'+colors[k]+'"/>';
  }
  $(id).innerHTML=html;
}
